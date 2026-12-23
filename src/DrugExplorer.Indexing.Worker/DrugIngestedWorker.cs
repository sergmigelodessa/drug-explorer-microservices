using System.Text.Json;
using Azure.Messaging.ServiceBus;
using DrugExplorer.Contracts.Indexing;
using DrugExplorer.Indexing.Core;
using Microsoft.Extensions.DependencyInjection;

namespace DrugExplorer.Indexing.Worker;

public sealed class DrugIngestedWorker(
    [FromKeyedServices("DrugIngested")] ServiceBusProcessor processor,
    IServiceScopeFactory scopes,
    IIndexingLock indexingLock,
    ILogger<DrugIngestedWorker> logger) : IHostedService
{
    private const int MaxAttempts = 5;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        processor.ProcessMessageAsync += ProcessMessageAsync;
        processor.ProcessErrorAsync += ProcessErrorAsync;
        await processor.StartProcessingAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken) =>
        await processor.StopProcessingAsync(cancellationToken);

    internal async Task ProcessMessageAsync(ProcessMessageEventArgs args)
    {
        DrugIngested? request;
        try
        {
            request = JsonSerializer.Deserialize<DrugIngested>(args.Message.Body.ToString(), JsonOptions);
        }
        catch (JsonException)
        {
            await args.DeadLetterMessageAsync(
                args.Message, "InvalidContract", "Invalid JSON contract.", args.CancellationToken);
            return;
        }

        if (request is null || request.SchemaVersion != DrugIngested.CurrentSchemaVersion ||
            request.MessageId == Guid.Empty || request.CorrelationId == Guid.Empty ||
            request.OccurredAtUtc == default || string.IsNullOrWhiteSpace(request.DrugKey) ||
            args.Message.MessageId != request.MessageId.ToString() ||
            args.Message.CorrelationId != request.CorrelationId.ToString())
        {
            await args.DeadLetterMessageAsync(
                args.Message, "InvalidContract", "Unsupported or invalid DrugIngested event.", args.CancellationToken);
            return;
        }

        IAsyncDisposable? lease = null;
        try
        {
            lease = await indexingLock.AcquireAsync(args.CancellationToken);
            using var scope = scopes.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<IIndexBuilder>()
                .BuildDrugAsync(request.DrugKey, args.CancellationToken);
            if (result.DrugsScanned == 0)
            {
                await args.DeadLetterMessageAsync(
                    args.Message,
                    "DrugNotFound",
                    "No matching drug key exists in the Drug Catalog.",
                    args.CancellationToken);
                return;
            }
            await args.CompleteMessageAsync(args.Message, args.CancellationToken);
            logger.LogInformation(
                "Processed DrugIngested {MessageId} for {DrugKey}: {Scanned} drugs, {Embedded} chunks",
                request.MessageId, request.DrugKey, result.DrugsScanned, result.ChunksEmbedded);
        }
        catch (OperationCanceledException) when (args.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "DrugIngested {MessageId} failed on attempt {Attempt}",
                request.MessageId, args.Message.DeliveryCount);
            if (lease is null) throw;

            if (args.Message.DeliveryCount >= MaxAttempts)
            {
                await args.DeadLetterMessageAsync(
                    args.Message, "IndexingFailed", "Drug indexing exhausted its attempts; see worker logs.",
                    args.CancellationToken);
            }
            else
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, args.Message.DeliveryCount))),
                    args.CancellationToken);
                await args.AbandonMessageAsync(args.Message, cancellationToken: args.CancellationToken);
            }
        }
        finally
        {
            if (lease is not null) await lease.DisposeAsync();
        }
    }

    private Task ProcessErrorAsync(ProcessErrorEventArgs args)
    {
        logger.LogError(args.Exception, "DrugIngested Service Bus processing error in {Source}", args.ErrorSource);
        return Task.CompletedTask;
    }
}
