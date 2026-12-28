# DrugExplorer Microservices - Azure Service Bus Implementation Guide

## Provider profile

The local development and test profile uses Qdrant and Ollama. They are local-only and must not be deployed to Azure. The Azure runtime target is Azure AI Search for vector search/indexing and Azure OpenAI Service for embeddings and chat. In this repository, the provider-neutral interfaces are `IEmbeddingService`, `IChatCompletionService`, `IVectorStore`, and `IVectorIndexWriter`.

This guide is split in two parts:

- **Part 1** documents the Service Bus usage that is actually implemented today (Phase 1 — asynchronous indexing). Names, types, and configuration keys here match the code in `src/DrugExplorer.Indexing.Service`, `src/DrugExplorer.Indexing.Worker`, `src/DrugExplorer.Indexing.Shared`, and `src/DrugExplorer.Contracts`.
- **Part 2** sketches the fan-out messaging planned for later phases (Analytics, Phase 4 of [microservices-architecture-plan.md](microservices-architecture-plan.md)). It is illustrative target guidance, not implemented yet; treat class and topic names there as a proposal, not a contract.

See [local indexing](local-indexing.md) for the full operational runbook and [DEVELOPMENT-PLAN.md](DEVELOPMENT-PLAN.md) for phase status. Run tests locally only. Use local Qdrant/Ollama for local provider integration tests and local fakes/mocks for Azure adapter tests; the test suite must not require live Azure services.

---

## Part 1: Implemented today — queue-based indexing commands (Phase 1)

### 1.1 Why a queue, not a topic

`BuildIndexRequested` has exactly one consumer group (`DrugExplorer.Indexing.Worker`) competing for messages. Per the plan's rule — *"use topics with independent subscriptions when multiple consumers need the same event; use queues for work handled by one competing-consumer group"* — this is a **queue**, not a topic. The queue name is `index-builds` (no sessions).

### 1.2 Contracts

Both messages live in `DrugExplorer.Contracts.Indexing` and are plain records with a schema version, a stable message ID, and a correlation ID:

```csharp
// src/DrugExplorer.Contracts/Indexing/BuildIndexRequested.cs
public sealed record BuildIndexRequested
{
    public const int CurrentSchemaVersion = 1;
    public required Guid MessageId { get; init; }
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required Guid CorrelationId { get; init; }
    public required Guid JobId { get; init; }
    public required DateTimeOffset RequestedAtUtc { get; init; }
    public string? DrugKey { get; init; }
}
```

```csharp
// src/DrugExplorer.Contracts/Indexing/DrugIngested.cs
public sealed record DrugIngested
{
    public const int CurrentSchemaVersion = 1;
    public required Guid MessageId { get; init; }
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required Guid CorrelationId { get; init; }
    public required DateTimeOffset OccurredAtUtc { get; init; }
    public required string DrugKey { get; init; }
}
```

> `DrugIngested` is produced by `DrugExplorer.DrugCatalog.Service` through its SQL outbox and consumed by `DrugExplorer.Indexing.Worker` from a dedicated queue. The worker fetches matching records through the protected Catalog API and refreshes their deterministic Qdrant points. Do not send it to the `index-builds` queue, whose consumer expects `BuildIndexRequested`. Legacy monolith events are dead-lettered if the matching record is not in Catalog.

### 1.3 Publishing: SQL outbox, not a generic event publisher

`DrugExplorer.Indexing.Service` never calls Service Bus directly from the HTTP request. `POST /indexing/jobs` writes one row to SQL (`IndexJobStore`) and returns `202 Accepted`. A background `OutboxPublisher` reads unpublished jobs and sends them:

```csharp
// src/DrugExplorer.Indexing.Service/OutboxPublisher.cs (simplified)
public sealed class OutboxPublisher(
    IIndexJobOutbox jobs, ServiceBusSender sender, ILogger<OutboxPublisher> logger) : BackgroundService
{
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
            var message = new ServiceBusMessage(BinaryData.FromString(JsonSerializer.Serialize(request)))
            {
                MessageId = job.MessageId.ToString(),
                CorrelationId = job.CorrelationId.ToString(),
                Subject = nameof(BuildIndexRequested),
                ContentType = "application/json"
            };
            await sender.SendMessageAsync(message, cancellationToken);
            await jobs.MarkPublishedAsync(job.JobId, cancellationToken);
        }
    }
}
```

If the API crashes between sending and marking the job published, the same `MessageId` may be sent again on the next pass — this is why consumers must be idempotent (1.5).

### 1.4 Consuming: competing consumer with SQL application lock

`DrugExplorer.Indexing.Worker` processes messages with a `ServiceBusProcessor` in `PeekLock` mode. Before running an index build it acquires a SQL application lock (`sp_getapplock`, resource `DrugExplorer.Indexing`) so that concurrent deliveries of the same or different jobs don't build the index twice at once:

```csharp
// src/DrugExplorer.Indexing.Worker/IndexingWorker.cs (simplified)
internal async Task ProcessMessageAsync(ProcessMessageEventArgs args)
{
    var request = JsonSerializer.Deserialize<BuildIndexRequested>(args.Message.Body.ToString());
    // ... validate SchemaVersion, MessageId, JobId, CorrelationId; dead-letter on mismatch ...

    await using var lease = await indexingLock.AcquireAsync(cancellationToken); // sp_getapplock
    var job = await jobs.GetAsync(request.JobId, cancellationToken);
    if (job.Status == "Completed") { await args.CompleteMessageAsync(args.Message, cancellationToken); return; }

    await jobs.MarkRunningAsync(job.JobId, cancellationToken);
    var result = await indexBuilder.BuildAsync(cancellationToken); // chunk, embed, upsert to Qdrant
    await jobs.MarkCompletedAsync(job.JobId, result.DrugsScanned, result.ChunksEmbedded,
        result.ChunksSkippedExisting, result.ChunksFailed, cancellationToken);
    await args.CompleteMessageAsync(args.Message, cancellationToken);
}
```

Qdrant point IDs are deterministic (derived from `DrugKey` + `ChunkType`), so re-running the same build is safe even if a message is redelivered.

### 1.5 Reliability: at-least-once, retry, dead-letter

- Delivery is **at-least-once**, never exactly-once.
- On failure the worker marks the job `RetryPending` and abandons the message with an increasing delay (`min(60, 2^DeliveryCount)` seconds).
- On the 5th delivery attempt the job is marked `Failed` and the message is dead-lettered with reason `IndexingFailed`.
- A structurally invalid message (wrong schema version, mismatched IDs, bad JSON) is dead-lettered immediately with reason `InvalidContract`, without retrying.
- The message is completed only after the SQL job row is marked `Completed` — never before the database write succeeds.
- A manual CLI can inspect and replay selected failed full-build dead letters.
  It schedules a new job through the SQL outbox; it is not automatic replay and
  does not support `DrugIngested` event dead letters. See [local indexing](local-indexing.md#manual-dead-letter-replay).

### 1.6 Configuration

Matches `src/DrugExplorer.Indexing.Service/appsettings.json` and `src/DrugExplorer.Indexing.Worker/appsettings.json`:

```json
{
  "ConnectionStrings": {
    "Indexing": "<SQL connection string, same database as the monolith's Drugs table>"
  },
  "ServiceBus": {
    "ConnectionString": "<Service Bus namespace connection string>",
    "QueueName": "index-builds"
  }
}
```

Both values are supplied as environment variables in local runs (`ConnectionStrings__Indexing`, `ServiceBus__ConnectionString`, `ServiceBus__QueueName`) — see [local indexing](local-indexing.md) for the full setup. The API currently authenticates with a Service Bus connection string, not managed identity; this is a known gap to close before any non-local deployment.

### 1.7 Azure CLI: creating the queue

```powershell
# Create the namespace (adjust SKU/region/cost to your subscription's agreement)
az servicebus namespace create `
  --resource-group drugexplorer-rg `
  --name drugexplorer `
  --location eastus `
  --sku Standard

# Create the single queue used by Phase 1 (no sessions)
az servicebus queue create `
  --resource-group drugexplorer-rg `
  --namespace-name drugexplorer `
  --name index-builds `
  --max-delivery-count 5

# Separate least-privilege SAS policies: Send for the API, Listen for the worker
az servicebus queue authorization-rule create `
  --resource-group drugexplorer-rg --namespace-name drugexplorer --queue-name index-builds `
  --name ApiSender --rights Send

az servicebus queue authorization-rule create `
  --resource-group drugexplorer-rg --namespace-name drugexplorer --queue-name index-builds `
  --name WorkerListener --rights Listen
```

---

## Part 2: Planned — fan-out events for Analytics (Phase 4, not implemented)

The sections below are proposals for messages that, per the plan, have **more than one interested party** or feed a read model that must not block user-facing requests. They are not implemented in `src/` yet. Introduce them only when the corresponding service (Drug Catalog, Semantic Search, RAG Answering, Analytics — see [DEVELOPMENT-PLAN.md](DEVELOPMENT-PLAN.md)) is actually extracted.

### 2.1 Why topics here

`SearchCompleted`, `RagAnswerCompleted`, and `SeedingCompleted` are **integration events**, not commands: the producing service doesn't need a reply, and Analytics is an additional subscriber that must not affect the producer's latency or availability. Use a topic per event type with one subscription per independent consumer, as recommended in the plan's Service Bus design section.

### 2.2 Proposed contracts (sketch)

Follow the same shape as the implemented contracts in `DrugExplorer.Contracts.Indexing`: a stable `MessageId`, `SchemaVersion`, `CorrelationId`, a UTC timestamp, and event-specific data. For example:

```csharp
// Proposed: DrugExplorer.Contracts.Analytics.SearchCompleted
public sealed record SearchCompleted
{
    public const int CurrentSchemaVersion = 1;
    public required Guid MessageId { get; init; }
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public required Guid CorrelationId { get; init; }
    public required DateTimeOffset OccurredAtUtc { get; init; }
    public required string Query { get; init; }
    public required int ResultCount { get; init; }
    public required long DurationMs { get; init; }
}
```

Apply the same outbox pattern as `OutboxPublisher` (1.3): the producing service commits its own transaction first, then publishes — never publish before the local write is durable.

### 2.3 Proposed topics and subscriptions

| Topic | Published by | Subscription | Consumer |
|---|---|---|---|
| `search-completed` | Drug Catalog and Search | `analytics` | Analytics |
| `rag-answer-completed` | RAG Answering | `analytics` | Analytics |
| `seeding-completed` | Seeding workflow | `analytics` | Analytics |

```powershell
# Illustrative — do not run until the producing service exists
az servicebus topic create --resource-group drugexplorer-rg --namespace-name drugexplorer --name search-completed
az servicebus topic subscription create `
  --resource-group drugexplorer-rg --namespace-name drugexplorer `
  --topic-name search-completed --name analytics
```

### 2.4 Proposed configuration shape

```json
{
  "ServiceBus": {
    "Namespace": "<namespace>.servicebus.windows.net",
    "Topics": {
      "SearchCompleted": "search-completed",
      "RagAnswerCompleted": "rag-answer-completed",
      "SeedingCompleted": "seeding-completed"
    },
    "Subscriptions": {
      "Analytics": "analytics"
    }
  }
}
```

In Azure, prefer managed identity over connection strings for these new services from the start, rather than carrying forward the connection-string approach used by the current local-only Phase 1 implementation.

---

## Conclusion

- Part 1 reflects the code as it exists: one queue (`index-builds`), two contracts (`BuildIndexRequested`, `DrugIngested`), SQL outbox on the publish side, SQL application lock + idempotent Qdrant writes + retry/dead-letter on the consume side.
- Part 2 is a proposal for Phase 4 fan-out messaging and must be updated (or removed) once Analytics is actually implemented, so it does not drift from the code again.
- See [DEVELOPMENT-PLAN.md](DEVELOPMENT-PLAN.md) for which gaps in Part 1 are still open and what unlocks Part 2.
