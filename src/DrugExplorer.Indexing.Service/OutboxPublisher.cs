using System.Text.Json;
using Azure.Messaging.ServiceBus;
using DrugExplorer.Contracts.Indexing;
using DrugExplorer.Indexing.Shared;

namespace DrugExplorer.Indexing.Service;

public sealed class OutboxPublisher(
    IIndexJobOutbox jobs,
    ServiceBusSender sender,
    ILogger<OutboxPublisher> logger) : BackgroundService
{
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
                logger.LogError(ex, "Outbox publishing failed; pending jobs will be retried.");
            }

            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }

    public async Task PublishPendingAsync(CancellationToken cancellationToken)
    {
        foreach (var job in await jobs.GetUnpublishedAsync(cancellationToken))
        {
            var request = new BuildIndexRequested
            {
                MessageId = job.MessageId,
                CorrelationId = job.CorrelationId,
                JobId = job.JobId,
                RequestedAtUtc = job.RequestedAtUtc
            };
            var message = new ServiceBusMessage(BinaryData.FromString(
                JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web))))
            {
                MessageId = job.MessageId.ToString(),
                CorrelationId = job.CorrelationId.ToString(),
                Subject = nameof(BuildIndexRequested),
                ContentType = "application/json"
            };
            await sender.SendMessageAsync(message, cancellationToken);
            await jobs.MarkPublishedAsync(job.JobId, cancellationToken);
            logger.LogInformation("Published indexing job {JobId}", job.JobId);
        }
    }
}
