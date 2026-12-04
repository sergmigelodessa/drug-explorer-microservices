using System.Text.Json;
using Azure.Messaging.ServiceBus;
using DrugExplorer.Contracts.Indexing;
using DrugExplorer.Indexing.Service;
using DrugExplorer.Indexing.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace DrugExplorer.Indexing.Service.Tests;

[TestClass]
public sealed class OutboxPublisherTests
{
    [TestMethod]
    public async Task PublishesContractAndMarksJobOnlyAfterSend()
    {
        var job = NewJob();
        var outbox = new FakeOutbox(job);
        var sender = new FakeSender();
        var publisher = new OutboxPublisher(outbox, sender, NullLogger<OutboxPublisher>.Instance);

        await publisher.PublishPendingAsync(CancellationToken.None);

        var message = sender.Messages.Single();
        var body = JsonSerializer.Deserialize<BuildIndexRequested>(message.Body.ToString(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.IsNotNull(body);
        Assert.AreEqual(job.JobId, body.JobId);
        Assert.AreEqual(job.MessageId, body.MessageId);
        Assert.AreEqual(job.CorrelationId.ToString(), message.CorrelationId);
        Assert.AreEqual(job.MessageId.ToString(), message.MessageId);
        Assert.IsTrue(outbox.Published);
    }

    [TestMethod]
    public async Task FailedSendLeavesJobUnpublished()
    {
        var outbox = new FakeOutbox(NewJob());
        var sender = new FakeSender { FailSend = true };
        var publisher = new OutboxPublisher(outbox, sender, NullLogger<OutboxPublisher>.Instance);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => publisher.PublishPendingAsync(CancellationToken.None));

        Assert.IsFalse(outbox.Published);
    }

    [TestMethod]
    public async Task RetryingAfterMarkFailureReusesMessageId()
    {
        var outbox = new FakeOutbox(NewJob()) { FailMark = true };
        var sender = new FakeSender();
        var publisher = new OutboxPublisher(outbox, sender, NullLogger<OutboxPublisher>.Instance);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => publisher.PublishPendingAsync(CancellationToken.None));
        outbox.FailMark = false;
        await publisher.PublishPendingAsync(CancellationToken.None);

        Assert.HasCount(2, sender.Messages);
        Assert.AreEqual(sender.Messages[0].MessageId, sender.Messages[1].MessageId);
        Assert.IsTrue(outbox.Published);
    }

    private static IndexJob NewJob()
    {
        var now = DateTimeOffset.UtcNow;
        return new IndexJob(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), now, "Pending",
            null, now, null, null, null, null, null);
    }

    private sealed class FakeOutbox(IndexJob job) : IIndexJobOutbox
    {
        public bool Published { get; private set; }
        public bool FailMark { get; set; }
        public Task<IReadOnlyList<IndexJob>> GetUnpublishedAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IndexJob>>(Published ? [] : [job]);
        public Task MarkPublishedAsync(Guid jobId, CancellationToken cancellationToken)
        {
            if (FailMark) throw new InvalidOperationException("mark failed");
            Assert.AreEqual(job.JobId, jobId);
            Published = true;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSender : ServiceBusSender
    {
        public List<ServiceBusMessage> Messages { get; } = [];
        public bool FailSend { get; set; }
        public override Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken = default)
        {
            if (FailSend) throw new InvalidOperationException("send failed");
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }
}
