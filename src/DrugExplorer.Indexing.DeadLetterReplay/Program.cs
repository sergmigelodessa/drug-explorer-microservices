using Azure.Messaging.ServiceBus;
using DrugExplorer.Indexing.DeadLetterReplay;

if (args.Length != 1 && args.Length != 2 ||
    (args.Length == 1 && args[0] != "list") ||
    (args.Length == 2 && (args[0] != "replay" || !long.TryParse(args[1], out var number) || number <= 0)))
{
    Console.Error.WriteLine("Usage: list | replay <DLQ sequence number>");
    return 2;
}

try
{
    var bus = RequiredEnvironment("ServiceBus__ConnectionString");
    var queue = RequiredEnvironment("ServiceBus__QueueName");
    if (queue.Length > 260)
        throw new InvalidOperationException("ServiceBus__QueueName must be at most 260 characters.");

    await using var client = new ServiceBusClient(bus);
    await using var receiver = client.CreateReceiver(queue, new ServiceBusReceiverOptions
    {
        SubQueue = SubQueue.DeadLetter,
        ReceiveMode = ServiceBusReceiveMode.PeekLock
    });

    if (args[0] == "list")
    {
        var messages = await receiver.PeekMessagesAsync(100);
        foreach (var message in messages)
            Console.WriteLine($"Sequence={message.SequenceNumber} MessageId={message.MessageId} " +
                $"Reason={message.DeadLetterReason} EnqueuedUtc={message.EnqueuedTime:O}");
        Console.WriteLine($"Listed {messages.Count} messages (maximum 100).");
        return 0;
    }

    var sql = RequiredEnvironment("ConnectionStrings__Indexing");
    var replay = new DeadLetterReplayer(receiver, new ReplayStore(sql), client.FullyQualifiedNamespace, queue);
    var jobId = await replay.ReplayAsync(long.Parse(args[1]), CancellationToken.None);
    Console.WriteLine($"Replay job {jobId} saved to the SQL outbox. Start Indexing.Service to publish it.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"DLQ operation failed: {ex.Message}");
    Console.Error.WriteLine("If scheduling succeeded but completion failed, retry the same sequence number; the SQL replay record prevents another job.");
    return 1;
}

static string RequiredEnvironment(string name)
{
    var value = Environment.GetEnvironmentVariable(name);
    return !string.IsNullOrWhiteSpace(value)
        ? value
        : throw new InvalidOperationException($"{name} is required.");
}
