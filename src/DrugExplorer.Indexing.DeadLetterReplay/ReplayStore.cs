using System.Data;
using DrugExplorer.Contracts.Indexing;
using Microsoft.Data.SqlClient;

namespace DrugExplorer.Indexing.DeadLetterReplay;

public interface IReplayStore
{
    Task<Guid> ScheduleAsync(string busNamespace, string queue, long sequenceNumber,
        BuildIndexRequested request, CancellationToken cancellationToken);
}

public sealed class ReplayStore(string connectionString) : IReplayStore
{
    public async Task<Guid> ScheduleAsync(string busNamespace, string queue, long sequenceNumber,
        BuildIndexRequested request, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var command = new SqlCommand("""
            DECLARE @existing uniqueidentifier;
            SELECT @existing = ReplayJobId
            FROM dbo.IndexingDeadLetterReplays WITH (UPDLOCK, HOLDLOCK)
            WHERE BusNamespace = @namespace AND QueueName = @queue AND SequenceNumber = @sequence;

            IF @existing IS NOT NULL
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM dbo.IndexingDeadLetterReplays r
                    INNER JOIN dbo.IndexingJobs j ON j.JobId = r.OriginalJobId
                    WHERE r.BusNamespace = @namespace AND r.QueueName = @queue AND r.SequenceNumber = @sequence
                      AND r.OriginalJobId = @original AND r.OriginalMessageId = @message
                      AND j.CorrelationId = @correlation AND j.RequestedAtUtc = @requested)
                    THROW 50001, 'Replay record does not match the dead-letter message.', 1;
                SELECT @existing;
                RETURN;
            END;

            SELECT @existing = ReplayJobId
            FROM dbo.IndexingDeadLetterReplays WITH (UPDLOCK, HOLDLOCK)
            WHERE OriginalJobId = @original;

            IF @existing IS NOT NULL
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM dbo.IndexingDeadLetterReplays r
                    INNER JOIN dbo.IndexingJobs j ON j.JobId = r.OriginalJobId
                    WHERE r.OriginalJobId = @original AND r.OriginalMessageId = @message
                      AND r.BusNamespace = @namespace AND r.QueueName = @queue
                      AND j.CorrelationId = @correlation AND j.RequestedAtUtc = @requested)
                    THROW 50003, 'Original job already has a replay from a different message or queue.', 1;
                SELECT @existing;
                RETURN;
            END;

            IF NOT EXISTS (
                SELECT 1 FROM dbo.IndexingJobs WITH (UPDLOCK, HOLDLOCK)
                WHERE JobId = @original AND MessageId = @message AND CorrelationId = @correlation
                  AND RequestedAtUtc = @requested AND Status = 'Failed')
                THROW 50002, 'Original job is missing, does not match, or is not Failed.', 1;

            INSERT INTO dbo.IndexingJobs
                (JobId, MessageId, CorrelationId, RequestedAtUtc, Status, UpdatedAtUtc)
            VALUES (@replay, @replayMessage, @correlation, @now, 'Pending', @now);

            INSERT INTO dbo.IndexingDeadLetterReplays
                (BusNamespace, QueueName, SequenceNumber, OriginalJobId, OriginalMessageId, ReplayJobId, CreatedAtUtc)
            VALUES (@namespace, @queue, @sequence, @original, @message, @replay, @now);

            SELECT @replay;
            """, connection, transaction);
        command.Parameters.Add("@namespace", SqlDbType.VarChar, 255).Value = busNamespace.ToLowerInvariant();
        command.Parameters.Add("@queue", SqlDbType.VarChar, 260).Value = queue.ToLowerInvariant();
        command.Parameters.Add("@sequence", SqlDbType.BigInt).Value = sequenceNumber;
        command.Parameters.Add("@original", SqlDbType.UniqueIdentifier).Value = request.JobId;
        command.Parameters.Add("@message", SqlDbType.UniqueIdentifier).Value = request.MessageId;
        command.Parameters.Add("@correlation", SqlDbType.UniqueIdentifier).Value = request.CorrelationId;
        command.Parameters.Add("@requested", SqlDbType.DateTimeOffset).Value = request.RequestedAtUtc;
        command.Parameters.Add("@replay", SqlDbType.UniqueIdentifier).Value = Guid.NewGuid();
        command.Parameters.Add("@replayMessage", SqlDbType.UniqueIdentifier).Value = Guid.NewGuid();
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = DateTimeOffset.UtcNow;

        var result = await command.ExecuteScalarAsync(cancellationToken);
        if (result is not Guid replayJobId)
            throw new InvalidOperationException("The replay transaction did not return a job ID.");
        await transaction.CommitAsync(cancellationToken);
        return replayJobId;
    }
}
