using System.Text.Json;
using Azure.Messaging.ServiceBus;
using DrugExplorer.Application.Interfaces;
using DrugExplorer.Contracts.Indexing;
using Microsoft.Extensions.Hosting;

namespace DrugExplorer.DrugCatalog.Service.Messaging;

public sealed class CatalogOutboxPublisher(
    IDrugIngestedOutbox outbox,
    ServiceBusSender sender,
    ILogger<CatalogOutboxPublisher> logger) : BackgroundService
{
    private const int BatchSize = 100;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PublishPendingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Drug Catalog outbox publishing failed; pending events will be retried.");
            }

            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }

    public async Task PublishPendingAsync(CancellationToken cancellationToken)
    {
        foreach (var item in await outbox.GetUnpublishedAsync(BatchSize, cancellationToken))
        {
            var contract = new DrugIngested
            {
                MessageId = item.Id,
                CorrelationId = item.CorrelationId,
                OccurredAtUtc = item.OccurredAtUtc,
                DrugKey = item.DrugKey
            };
            var message = new ServiceBusMessage(BinaryData.FromString(
                JsonSerializer.Serialize(contract, JsonOptions)))
            {
                MessageId = item.Id.ToString(),
                CorrelationId = item.CorrelationId.ToString(),
                Subject = nameof(DrugIngested),
                ContentType = "application/json"
            };
            await sender.SendMessageAsync(message, cancellationToken);
            await outbox.MarkPublishedAsync(item.Id, cancellationToken);
            logger.LogInformation("Published DrugIngested for {DrugKey}", item.DrugKey);
        }
    }
}
