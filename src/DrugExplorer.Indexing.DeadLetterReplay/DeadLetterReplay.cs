using System.Text.Json;
using System.Diagnostics;
using Azure.Messaging.ServiceBus;
using DrugExplorer.Contracts.Indexing;

namespace DrugExplorer.Indexing.DeadLetterReplay;

public sealed class DeadLetterReplayer(ServiceBusReceiver receiver, IReplayStore store, string busNamespace, string queue)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<Guid> ReplayAsync(long sequenceNumber, CancellationToken cancellationToken)
    {
        var locked = new List<ServiceBusReceivedMessage>();
        ServiceBusReceivedMessage? completed = null;
        var scan = Stopwatch.StartNew();
        try
        {
            while (locked.Count < 100 && scan.Elapsed < TimeSpan.FromSeconds(15))
            {
                var batch = await receiver.ReceiveMessagesAsync(100 - locked.Count, TimeSpan.FromSeconds(2), cancellationToken);
                if (batch.Count == 0) break;
                locked.AddRange(batch);
                var selected = batch.FirstOrDefault(message => message.SequenceNumber == sequenceNumber);
                if (selected is null) continue;

                var request = ParseRequest(selected);
                await receiver.RenewMessageLockAsync(selected, cancellationToken);
                var replayJobId = await store.ScheduleAsync(busNamespace, queue, sequenceNumber, request, cancellationToken);
                await receiver.CompleteMessageAsync(selected, cancellationToken);
                completed = selected;
                return replayJobId;
            }

            throw new InvalidOperationException("Message not found among the first 100 available DLQ messages within 15 seconds.");
        }
        finally
        {
            foreach (var message in locked.Where(message => message != completed))
            {
                try
                {
                    await receiver.AbandonMessageAsync(message, cancellationToken: CancellationToken.None);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"Could not release DLQ message {message.SequenceNumber}; its lock will expire: {ex.Message}");
                }
            }
        }
    }

    private static BuildIndexRequested ParseRequest(ServiceBusReceivedMessage message)
    {
        BuildIndexRequested? request;
        try
        {
            request = JsonSerializer.Deserialize<BuildIndexRequested>(message.Body.ToString(), JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("The DLQ message has an invalid JSON contract and cannot be replayed.", ex);
        }

        if (request is null || request.SchemaVersion != BuildIndexRequested.CurrentSchemaVersion ||
            request.MessageId == Guid.Empty || request.JobId == Guid.Empty || request.CorrelationId == Guid.Empty ||
            request.RequestedAtUtc == default || request.DrugKey is not null ||
            message.MessageId != request.MessageId.ToString())
            throw new InvalidOperationException("The DLQ message has an unsupported or invalid indexing contract.");
        return request;
    }
}
