using System.Text.Json;
using Azure.Messaging.ServiceBus;
using DrugExplorer.Contracts.Indexing;
using DrugExplorer.Indexing.Core;
using DrugExplorer.Indexing.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace DrugExplorer.Indexing.Worker;

public sealed class IndexingWorker(
    [FromKeyedServices("Indexing")] ServiceBusProcessor processor,
    IIndexJobStore jobs,
    IServiceScopeFactory scopes,
    IIndexingLock indexingLock,
    ILogger<IndexingWorker> logger) : IHostedService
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
        BuildIndexRequested? request;
        try
        {
            request = JsonSerializer.Deserialize<BuildIndexRequested>(args.Message.Body.ToString(), JsonOptions);
        }
        catch (JsonException)
        {
            await args.DeadLetterMessageAsync(args.Message, "InvalidContract", "Invalid JSON contract.", args.CancellationToken);
            return;
        }

        if (request is null || request.SchemaVersion != BuildIndexRequested.CurrentSchemaVersion ||
            request.MessageId == Guid.Empty || request.JobId == Guid.Empty || request.CorrelationId == Guid.Empty ||
            request.RequestedAtUtc == default || request.DrugKey is not null ||
            args.Message.MessageId != request.MessageId.ToString())
        {
            await args.DeadLetterMessageAsync(args.Message, "InvalidContract", "Unsupported or invalid indexing request.", args.CancellationToken);
            return;
        }

        var cancellationToken = args.CancellationToken;
        IAsyncDisposable? lease = null;
        try
        {
            lease = await indexingLock.AcquireAsync(cancellationToken);

            var job = await jobs.GetAsync(request.JobId, cancellationToken);
            if (job is null || job.MessageId != request.MessageId || job.CorrelationId != request.CorrelationId)
            {
                await args.DeadLetterMessageAsync(args.Message, "UnknownJob", "The request does not match an indexing job.", cancellationToken);
                return;
            }
            if (job.Status == "Completed")
            {
                await args.CompleteMessageAsync(args.Message, cancellationToken);
                return;
            }
            if (job.Status == "Failed")
            {
                await args.DeadLetterMessageAsync(args.Message, "IndexingFailed", "The job exhausted its attempts.", cancellationToken);
                return;
            }

            await jobs.MarkRunningAsync(job.JobId, cancellationToken);
            using var scope = scopes.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<IIndexBuilder>().BuildAsync(cancellationToken);
            await jobs.MarkCompletedAsync(job.JobId, result.DrugsScanned, result.ChunksEmbedded,
                result.ChunksSkippedExisting, result.ChunksFailed, cancellationToken);
            await args.CompleteMessageAsync(args.Message, cancellationToken);
            logger.LogInformation("Indexing job {JobId} completed", job.JobId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Indexing job {JobId} failed on attempt {Attempt}", request.JobId, args.Message.DeliveryCount);
            if (lease is null)
                throw;
            var current = await jobs.GetAsync(request.JobId, cancellationToken);
            if (current is null || current.MessageId != request.MessageId || current.CorrelationId != request.CorrelationId)
                throw;
            if (current.Status == "Completed")
                throw;

            var final = args.Message.DeliveryCount >= MaxAttempts;
            await jobs.MarkRetryAsync(request.JobId, "Indexing failed; see worker logs for details.", final, cancellationToken);
            if (final)
            {
                await args.DeadLetterMessageAsync(args.Message, "IndexingFailed", "Indexing exhausted its attempts; see worker logs.", cancellationToken);
            }
            else
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, args.Message.DeliveryCount))), cancellationToken);
                await args.AbandonMessageAsync(args.Message, cancellationToken: cancellationToken);
            }
        }
        finally
        {
            if (lease is not null) await lease.DisposeAsync();
        }
    }

    private Task ProcessErrorAsync(ProcessErrorEventArgs args)
    {
        logger.LogError(args.Exception, "Service Bus processing error in {Source}", args.ErrorSource);
        return Task.CompletedTask;
    }
}
