using System.Data;
using Microsoft.Data.SqlClient;

namespace DrugExplorer.Indexing.Shared;

public sealed class IndexJobStore(string connectionString) : IIndexJobOutbox, IIndexJobStore
{
    public async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(
            "SELECT OBJECT_ID(N'dbo.IndexingJobs', N'U')", connection);
        if (await command.ExecuteScalarAsync(cancellationToken) is DBNull or null)
            throw new InvalidOperationException("The dbo.IndexingJobs table is missing. Apply scripts\\indexing-jobs.sql first.");
    }

    public async Task<IndexJob> CreateAsync(CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var correlationId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand("""
            INSERT INTO dbo.IndexingJobs (JobId, MessageId, CorrelationId, RequestedAtUtc, Status, UpdatedAtUtc)
            VALUES (@id, @message, @correlation, @now, 'Pending', @now)
            """, connection);
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        command.Parameters.Add("@message", SqlDbType.UniqueIdentifier).Value = messageId;
        command.Parameters.Add("@correlation", SqlDbType.UniqueIdentifier).Value = correlationId;
        command.Parameters.Add("@now", SqlDbType.DateTimeOffset).Value = now;
        await command.ExecuteNonQueryAsync(cancellationToken);
        return new IndexJob(id, messageId, correlationId, now, "Pending", null, now, null, null, null, null, null);
    }

    public async Task<IndexJob?> GetAsync(Guid jobId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(SelectColumns + " WHERE JobId = @id", connection);
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = jobId;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadJob(reader) : null;
    }

    public async Task<IReadOnlyList<IndexJob>> GetUnpublishedAsync(CancellationToken cancellationToken)
    {
        var jobs = new List<IndexJob>();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(
            SelectColumns + " WHERE PublishedAtUtc IS NULL ORDER BY RequestedAtUtc, JobId", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            jobs.Add(ReadJob(reader));
        return jobs;
    }

    public async Task MarkPublishedAsync(Guid jobId, CancellationToken cancellationToken)
    {
        await ExecuteUpdateAsync("""
            UPDATE dbo.IndexingJobs SET PublishedAtUtc = COALESCE(PublishedAtUtc, TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'))
            WHERE JobId = @id
            """, jobId, null, null, cancellationToken);
    }

    public async Task MarkRunningAsync(Guid jobId, CancellationToken cancellationToken) =>
        await ExecuteUpdateAsync("""
            UPDATE dbo.IndexingJobs SET Status = 'Running', UpdatedAtUtc = TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'), Error = NULL
            WHERE JobId = @id AND Status <> 'Completed'
            """, jobId, null, null, cancellationToken);

    public async Task MarkRetryAsync(Guid jobId, string error, bool final, CancellationToken cancellationToken) =>
        await ExecuteUpdateAsync("""
            UPDATE dbo.IndexingJobs SET Status = @status, UpdatedAtUtc = TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'), Error = @error
            WHERE JobId = @id AND Status <> 'Completed'
            """, jobId, final ? "Failed" : "RetryPending", error, cancellationToken);

    public async Task MarkCompletedAsync(Guid jobId, int scanned, int embedded, int skipped, int failed, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand("""
            UPDATE dbo.IndexingJobs
            SET Status = 'Completed', UpdatedAtUtc = TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'), Error = NULL,
                DrugsScanned = @scanned, ChunksEmbedded = @embedded, ChunksSkippedExisting = @skipped, ChunksFailed = @failed
            WHERE JobId = @id
            """, connection);
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = jobId;
        command.Parameters.Add("@scanned", SqlDbType.Int).Value = scanned;
        command.Parameters.Add("@embedded", SqlDbType.Int).Value = embedded;
        command.Parameters.Add("@skipped", SqlDbType.Int).Value = skipped;
        command.Parameters.Add("@failed", SqlDbType.Int).Value = failed;
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException($"Indexing job {jobId} no longer exists.");
    }

    private async Task ExecuteUpdateAsync(string sql, Guid jobId, string? status, string? error, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = jobId;
        if (status is not null) command.Parameters.Add("@status", SqlDbType.VarChar, 20).Value = status;
        if (error is not null) command.Parameters.Add("@error", SqlDbType.NVarChar, 2000).Value = error[..Math.Min(error.Length, 2000)];
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException($"Indexing job {jobId} no longer exists or is already completed.");
    }

    private const string SelectColumns = """
        SELECT TOP (100) JobId, MessageId, CorrelationId, RequestedAtUtc, Status, PublishedAtUtc, UpdatedAtUtc,
               DrugsScanned, ChunksEmbedded, ChunksSkippedExisting, ChunksFailed, Error
        FROM dbo.IndexingJobs
        """;

    private static IndexJob ReadJob(SqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetFieldValue<DateTimeOffset>(3),
        reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
        reader.GetFieldValue<DateTimeOffset>(6), reader.IsDBNull(7) ? null : reader.GetInt32(7),
        reader.IsDBNull(8) ? null : reader.GetInt32(8), reader.IsDBNull(9) ? null : reader.GetInt32(9),
        reader.IsDBNull(10) ? null : reader.GetInt32(10), reader.IsDBNull(11) ? null : reader.GetString(11));
}
