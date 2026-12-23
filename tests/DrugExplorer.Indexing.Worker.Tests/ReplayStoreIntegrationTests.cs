using DrugExplorer.Contracts.Indexing;
using DrugExplorer.Indexing.DeadLetterReplay;
using DrugExplorer.Indexing.Shared;
using Microsoft.Data.SqlClient;

namespace DrugExplorer.Indexing.Worker.Tests;

[TestClass]
public sealed class ReplayStoreIntegrationTests
{
    [TestMethod]
    [TestCategory("SqlIntegration")]
    public async Task SchedulingIsAtomicAndIdempotentForDuplicateDeadLetters()
    {
        var connectionString = Environment.GetEnvironmentVariable("DRUGEXPLORER_REPLAY_TEST_SQL");
        if (string.IsNullOrWhiteSpace(connectionString))
            Assert.Inconclusive("Set DRUGEXPLORER_REPLAY_TEST_SQL to an isolated database with both indexing SQL scripts applied.");

        var jobs = new IndexJobStore(connectionString);
        var original = await jobs.CreateAsync(CancellationToken.None);
        var pending = await jobs.CreateAsync(CancellationToken.None);
        await jobs.MarkRetryAsync(original.JobId, "test failure", true, CancellationToken.None);
        var store = new ReplayStore(connectionString);
        var request = Request(original);
        var busNamespace = $"{Guid.NewGuid():N}.servicebus.windows.net";

        try
        {
            var concurrent = await Task.WhenAll(
                store.ScheduleAsync(busNamespace, "index-builds", 1, request, CancellationToken.None),
                store.ScheduleAsync(busNamespace, "index-builds", 1, request, CancellationToken.None));
            var replayId = concurrent[0];
            Assert.AreEqual(replayId, concurrent[1]);
            Assert.AreEqual(replayId, await store.ScheduleAsync(busNamespace, "index-builds", 1, request, CancellationToken.None));
            Assert.AreEqual(replayId, await store.ScheduleAsync(busNamespace, "index-builds", 2, request, CancellationToken.None));
            var replay = await jobs.GetAsync(replayId, CancellationToken.None);
            Assert.IsNotNull(replay);
            Assert.AreEqual("Pending", replay.Status);
            Assert.AreEqual(original.CorrelationId, replay.CorrelationId);
            Assert.AreNotEqual(original.MessageId, replay.MessageId);
            Assert.AreEqual("Failed", (await jobs.GetAsync(original.JobId, CancellationToken.None))?.Status);

            await Assert.ThrowsExactlyAsync<SqlException>(() =>
                store.ScheduleAsync(busNamespace, "index-builds", 3, Request(pending), CancellationToken.None));
            await Assert.ThrowsExactlyAsync<SqlException>(() =>
                store.ScheduleAsync(busNamespace, "index-builds", 1,
                    request with { CorrelationId = Guid.NewGuid() }, CancellationToken.None));
        }
        finally
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new SqlCommand("""
                DECLARE @replay uniqueidentifier;
                SELECT @replay = ReplayJobId FROM dbo.IndexingDeadLetterReplays WHERE OriginalJobId = @original;
                DELETE FROM dbo.IndexingDeadLetterReplays WHERE OriginalJobId = @original;
                DELETE FROM dbo.IndexingJobs WHERE JobId IN (@original, @pending, @replay);
                """, connection);
            command.Parameters.AddWithValue("@original", original.JobId);
            command.Parameters.AddWithValue("@pending", pending.JobId);
            await command.ExecuteNonQueryAsync();
        }
    }

    private static BuildIndexRequested Request(IndexJob job) => new()
    {
        JobId = job.JobId,
        MessageId = job.MessageId,
        CorrelationId = job.CorrelationId,
        RequestedAtUtc = job.RequestedAtUtc
    };
}
