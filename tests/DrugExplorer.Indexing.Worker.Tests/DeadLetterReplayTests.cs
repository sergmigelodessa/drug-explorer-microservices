using System.Text.Json;
using Azure.Messaging.ServiceBus;
using DrugExplorer.Contracts.Indexing;
using DrugExplorer.Indexing.DeadLetterReplay;

namespace DrugExplorer.Indexing.Worker.Tests;

[TestClass]
public sealed class DeadLetterReplayTests
{
    [TestMethod]
    public async Task ReplaysOnlySelectedMessageAndReleasesOthers()
    {
        var other = Message(10);
        var selected = Message(11);
        var receiver = new FakeReceiver(other, selected);
        var store = new FakeReplayStore();

        var id = await new DeadLetterReplayer(receiver, store, "example.servicebus.windows.net", "index-builds")
            .ReplayAsync(11, CancellationToken.None);

        Assert.AreEqual(store.JobId, id);
        Assert.AreEqual(11L, store.Sequence);
        Assert.AreEqual(selected, receiver.Completed);
        CollectionAssert.AreEqual(new[] { other }, receiver.Abandoned);
    }

    [TestMethod]
    public async Task InvalidContractIsNotScheduledOrCompleted()
    {
        var invalid = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString("{"), messageId: "invalid", sequenceNumber: 12);
        var receiver = new FakeReceiver(invalid);
        var store = new FakeReplayStore();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            new DeadLetterReplayer(receiver, store, "example", "queue").ReplayAsync(12, CancellationToken.None));

        Assert.AreEqual(0, store.Calls);
        Assert.IsNull(receiver.Completed);
        CollectionAssert.AreEqual(new[] { invalid }, receiver.Abandoned);
    }

    [TestMethod]
    public async Task FailedCompletionCanBeRetriedWithoutAnotherJob()
    {
        var message = Message(13);
        var receiver = new FakeReceiver(message) { FailCompletion = true };
        var store = new FakeReplayStore();
        var replay = new DeadLetterReplayer(receiver, store, "example", "queue");

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => replay.ReplayAsync(13, CancellationToken.None));
        Assert.IsNull(receiver.Completed);
        receiver.FailCompletion = false;
        var result = await replay.ReplayAsync(13, CancellationToken.None);

        Assert.AreEqual(store.JobId, result);
        Assert.AreEqual(2, store.Calls);
        Assert.AreEqual(1, store.Created);
        Assert.AreEqual(message, receiver.Completed);
    }

    [TestMethod]
    public async Task MissingSelectionReleasesMessagesWithoutScheduling()
    {
        var message = Message(14);
        var receiver = new FakeReceiver(message);
        var store = new FakeReplayStore();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            new DeadLetterReplayer(receiver, store, "example", "queue").ReplayAsync(99, CancellationToken.None));
        Assert.AreEqual(0, store.Calls);
        CollectionAssert.AreEqual(new[] { message }, receiver.Abandoned);
    }

    [TestMethod]
    public async Task StoreFailureDoesNotRemoveDeadLetterMessage()
    {
        var message = Message(15);
        var receiver = new FakeReceiver(message);
        var store = new FakeReplayStore { Fail = true };

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            new DeadLetterReplayer(receiver, store, "example", "queue").ReplayAsync(15, CancellationToken.None));

        Assert.IsNull(receiver.Completed);
        CollectionAssert.AreEqual(new[] { message }, receiver.Abandoned);
    }

    [TestMethod]
    public async Task MismatchedMessageIdIsNotScheduled()
    {
        var valid = Message(16);
        var invalid = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: valid.Body, messageId: Guid.NewGuid().ToString(), sequenceNumber: 16);
        var receiver = new FakeReceiver(invalid);
        var store = new FakeReplayStore();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            new DeadLetterReplayer(receiver, store, "example", "queue").ReplayAsync(16, CancellationToken.None));
        Assert.AreEqual(0, store.Calls);
        Assert.IsNull(receiver.Completed);
    }

    private static ServiceBusReceivedMessage Message(long sequence)
    {
        var request = new BuildIndexRequested
        {
            MessageId = Guid.NewGuid(), JobId = Guid.NewGuid(), CorrelationId = Guid.NewGuid(),
            RequestedAtUtc = DateTimeOffset.UtcNow
        };
        return ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString(JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web))),
            messageId: request.MessageId.ToString(), sequenceNumber: sequence);
    }

    private sealed class FakeReplayStore : IReplayStore
    {
        public Guid JobId { get; } = Guid.NewGuid();
        public int Calls { get; private set; }
        public int Created { get; private set; }
        public long Sequence { get; private set; }
        public bool Fail { get; set; }
        public Task<Guid> ScheduleAsync(string busNamespace, string queue, long sequenceNumber,
            BuildIndexRequested request, CancellationToken cancellationToken)
        {
            Calls++;
            if (Fail) throw new InvalidOperationException("Simulated database failure");
            if (Created == 0) Created++;
            Sequence = sequenceNumber;
            return Task.FromResult(JobId);
        }
    }

    private sealed class FakeReceiver(params ServiceBusReceivedMessage[] messages) : ServiceBusReceiver
    {
        private bool received;
        public bool FailCompletion { get; set; }
        public ServiceBusReceivedMessage? Completed { get; private set; }
        public List<ServiceBusReceivedMessage> Abandoned { get; } = [];

        public override Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveMessagesAsync(
            int maxMessages, TimeSpan? maxWaitTime = null, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<ServiceBusReceivedMessage> result = received ? [] : messages;
            received = true;
            return Task.FromResult(result);
        }

        public override Task RenewMessageLockAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
        {
            if (FailCompletion) throw new InvalidOperationException("Simulated completion failure");
            Completed = message;
            return Task.CompletedTask;
        }

        public override Task AbandonMessageAsync(ServiceBusReceivedMessage message,
            IDictionary<string, object>? propertiesToModify = null, CancellationToken cancellationToken = default)
        {
            Abandoned.Add(message);
            received = false;
            return Task.CompletedTask;
        }
    }
}
