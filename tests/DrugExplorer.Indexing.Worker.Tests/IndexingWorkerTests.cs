using System.Text.Json;
using Azure.Messaging.ServiceBus;
using DrugExplorer.Contracts.Indexing;
using DrugExplorer.Indexing.Core;
using DrugExplorer.Indexing.Shared;
using DrugExplorer.Indexing.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DrugExplorer.Indexing.Worker.Tests;

[TestClass]
public sealed class IndexingWorkerTests
{
    [TestMethod]
    public async Task SuccessfulBuildPersistsResultBeforeAcknowledgingMessage()
    {
        var job = NewJob("Pending");
        var store = new FakeStore(job);
        var builder = new FakeBuilder { Fail = false };
        using var services = Services(builder);
        var receiver = new FakeReceiver();
        var worker = NewWorker(store, services);

        await worker.ProcessMessageAsync(Args(job, receiver));

        Assert.IsTrue(builder.Called);
        Assert.AreEqual("Completed", store.Job.Status);
        Assert.AreEqual(2, store.Job.DrugsScanned);
        Assert.IsTrue(receiver.Completed);
        Assert.IsFalse(receiver.DeadLettered);
    }

    [TestMethod]
    public async Task CompletedDuplicateIsAcknowledgedWithoutRebuilding()
    {
        var job = NewJob("Completed");
        var store = new FakeStore(job);
        var builder = new FakeBuilder();
        using var services = Services(builder);
        var receiver = new FakeReceiver();
        var worker = NewWorker(store, services);

        await worker.ProcessMessageAsync(Args(job, receiver));

        Assert.IsTrue(receiver.Completed);
        Assert.IsFalse(builder.Called);
        Assert.IsFalse(receiver.DeadLettered);
    }

    [TestMethod]
    public async Task FinalFailedAttemptMarksJobFailedAndDeadLetters()
    {
        var job = NewJob("Pending");
        var store = new FakeStore(job);
        var builder = new FakeBuilder();
        using var services = Services(builder);
        var receiver = new FakeReceiver();
        var worker = NewWorker(store, services);

        await worker.ProcessMessageAsync(Args(job, receiver, deliveryCount: 5));

        Assert.IsTrue(builder.Called);
        Assert.AreEqual("Failed", store.Job.Status);
        Assert.IsTrue(receiver.DeadLettered);
        Assert.IsFalse(receiver.Completed);
    }

    [TestMethod]
    public async Task FailedAttemptIsAbandonedForRetry()
    {
        var job = NewJob("Pending");
        var store = new FakeStore(job);
        using var services = Services(new FakeBuilder());
        var receiver = new FakeReceiver();
        var worker = NewWorker(store, services);

        await worker.ProcessMessageAsync(Args(job, receiver));

        Assert.AreEqual("RetryPending", store.Job.Status);
        Assert.IsTrue(receiver.Abandoned);
        Assert.IsFalse(receiver.DeadLettered);
    }

    [TestMethod]
    public async Task InvalidMessageIsDeadLetteredWithoutProcessing()
    {
        var job = NewJob("Pending");
        var store = new FakeStore(job);
        var builder = new FakeBuilder();
        using var services = Services(builder);
        var receiver = new FakeReceiver();
        var worker = NewWorker(store, services);
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{"), messageId: "invalid");

        await worker.ProcessMessageAsync(new ProcessMessageEventArgs(message, receiver, CancellationToken.None));

        Assert.IsTrue(receiver.DeadLettered);
        Assert.IsFalse(builder.Called);
        Assert.AreEqual("Pending", store.Job.Status);
    }

    [TestMethod]
    public async Task DrugIngestedEventRefreshesThatDrugAndAcknowledgesAfterSuccess()
    {
        var builder = new FakeBuilder { Fail = false };
        using var services = Services(builder);
        var receiver = new FakeReceiver();
        var worker = NewDrugIngestedWorker(services);

        await worker.ProcessMessageAsync(DrugIngestedArgs(receiver));

        Assert.IsTrue(builder.DrugCalled);
        Assert.AreEqual("aspirin|example", builder.DrugKey);
        Assert.IsTrue(receiver.Completed);
        Assert.IsFalse(receiver.DeadLettered);
    }

    [TestMethod]
    public async Task InvalidDrugIngestedEventIsDeadLetteredWithoutIndexing()
    {
        var builder = new FakeBuilder();
        using var services = Services(builder);
        var receiver = new FakeReceiver();
        var worker = NewDrugIngestedWorker(services);
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString("{"), messageId: "invalid");

        await worker.ProcessMessageAsync(new ProcessMessageEventArgs(message, receiver, CancellationToken.None));

        Assert.IsTrue(receiver.DeadLettered);
        Assert.IsFalse(builder.DrugCalled);
    }

    [TestMethod]
    public async Task DrugIngestedEventWithoutCatalogRecordIsDeadLettered()
    {
        var builder = new FakeBuilder { Fail = false, DrugsScannedResult = 0 };
        using var services = Services(builder);
        var receiver = new FakeReceiver();
        var worker = NewDrugIngestedWorker(services);

        await worker.ProcessMessageAsync(DrugIngestedArgs(receiver));

        Assert.IsTrue(receiver.DeadLettered);
        Assert.IsFalse(receiver.Completed);
    }

    private static IndexingWorker NewWorker(FakeStore store, ServiceProvider services) =>
        new(new FakeProcessor(), store, services.GetRequiredService<IServiceScopeFactory>(),
            new FakeLock(), NullLogger<IndexingWorker>.Instance);

    private static DrugIngestedWorker NewDrugIngestedWorker(ServiceProvider services) =>
        new(new FakeProcessor(), services.GetRequiredService<IServiceScopeFactory>(),
            new FakeLock(), NullLogger<DrugIngestedWorker>.Instance);

    private static ServiceProvider Services(FakeBuilder builder) =>
        new ServiceCollection().AddSingleton<IIndexBuilder>(builder).BuildServiceProvider();

    private static IndexJob NewJob(string status)
    {
        var now = DateTimeOffset.UtcNow;
        return new IndexJob(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), now, status,
            now, now, null, null, null, null, null);
    }

    private static ProcessMessageEventArgs Args(IndexJob job, FakeReceiver receiver, int deliveryCount = 1)
    {
        var request = new BuildIndexRequested
        {
            MessageId = job.MessageId,
            CorrelationId = job.CorrelationId,
            JobId = job.JobId,
            RequestedAtUtc = job.RequestedAtUtc
        };
        var body = JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString(body), messageId: job.MessageId.ToString(), deliveryCount: deliveryCount);
        return new ProcessMessageEventArgs(message, receiver, CancellationToken.None);
    }

    private static ProcessMessageEventArgs DrugIngestedArgs(FakeReceiver receiver)
    {
        var request = new DrugIngested
        {
            MessageId = Guid.NewGuid(),
            CorrelationId = Guid.NewGuid(),
            OccurredAtUtc = DateTimeOffset.UtcNow,
            DrugKey = "aspirin|example"
        };
        var body = JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString(body),
            messageId: request.MessageId.ToString(),
            correlationId: request.CorrelationId.ToString());
        return new ProcessMessageEventArgs(message, receiver, CancellationToken.None);
    }

    private sealed class FakeStore(IndexJob job) : IIndexJobStore
    {
        public IndexJob Job { get; private set; } = job;
        public Task<IndexJob?> GetAsync(Guid jobId, CancellationToken cancellationToken) =>
            Task.FromResult<IndexJob?>(jobId == Job.JobId ? Job : null);
        public Task MarkRunningAsync(Guid jobId, CancellationToken cancellationToken)
        {
            Job = Job with { Status = "Running" };
            return Task.CompletedTask;
        }
        public Task MarkRetryAsync(Guid jobId, string error, bool final, CancellationToken cancellationToken)
        {
            Job = Job with { Status = final ? "Failed" : "RetryPending", Error = error };
            return Task.CompletedTask;
        }
        public Task MarkCompletedAsync(Guid jobId, int scanned, int embedded, int skipped, int failed, CancellationToken cancellationToken)
        {
            Job = Job with { Status = "Completed", DrugsScanned = scanned, ChunksEmbedded = embedded,
                ChunksSkippedExisting = skipped, ChunksFailed = failed };
            return Task.CompletedTask;
        }
    }

    private sealed class FakeBuilder : IIndexBuilder
    {
        public bool Called { get; private set; }
        public bool DrugCalled { get; private set; }
        public string? DrugKey { get; private set; }
        public int DrugsScannedResult { get; set; } = 1;
        public bool Fail { get; set; } = true;
        public Task<IndexBuildResult> BuildAsync(CancellationToken cancellationToken = default)
        {
            Called = true;
            if (Fail) throw new InvalidOperationException("Simulated indexing failure");
            return Task.FromResult(new IndexBuildResult(2, 1, 1, 0));
        }

        public Task<IndexBuildResult> BuildDrugAsync(string drugKey, CancellationToken cancellationToken = default)
        {
            DrugCalled = true;
            DrugKey = drugKey;
            if (Fail) throw new InvalidOperationException("Simulated drug indexing failure");
            return Task.FromResult(new IndexBuildResult(DrugsScannedResult, DrugsScannedResult == 0 ? 0 : 1, 0, 0));
        }
    }

    private sealed class FakeLock : IIndexingLock, IAsyncDisposable
    {
        public Task<IAsyncDisposable> AcquireAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IAsyncDisposable>(this);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeProcessor : ServiceBusProcessor { }

    private sealed class FakeReceiver : ServiceBusReceiver
    {
        public bool Completed { get; private set; }
        public bool DeadLettered { get; private set; }
        public bool Abandoned { get; private set; }
        public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
        {
            Completed = true;
            return Task.CompletedTask;
        }
        public override Task AbandonMessageAsync(ServiceBusReceivedMessage message,
            IDictionary<string, object>? propertiesToModify = null, CancellationToken cancellationToken = default)
        {
            Abandoned = true;
            return Task.CompletedTask;
        }
        public override Task DeadLetterMessageAsync(ServiceBusReceivedMessage message, string deadLetterReason,
            string deadLetterErrorDescription = null!, CancellationToken cancellationToken = default)
        {
            DeadLettered = true;
            return Task.CompletedTask;
        }
    }
}
