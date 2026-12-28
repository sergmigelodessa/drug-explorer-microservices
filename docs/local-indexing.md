# First Local Slice: Asynchronous Indexing

This document describes the current local implementation, not the future Azure
architecture. SQL Server, Ollama, and Qdrant run locally. The Drug Catalog owns
drug records in its `DrugCatalog` schema; the indexing API and worker communicate
through Azure Service Bus, and the worker reads catalog records through the
Catalog's internal HTTP API. This project does not automatically create Azure
resources.

## How a request is processed

1. `Indexing API` accepts `POST /indexing/jobs`, saves the job to SQL, and returns
   `202 Accepted` with a `jobId` and a status URL. The response means that the job
   has been **saved**, not that indexing has finished or even that the message has
   already been sent.
2. The API's background publisher reads unpublished jobs from the same table and
   sends `BuildIndexRequested` to the queue. After the send is acknowledged, it
   marks the message as published. If the queue is unavailable, the attempt is
   retried approximately every 10 seconds. Therefore, the API must be running to
   publish pending jobs.
3. `Indexing Worker` receives the message, requests drug pages from
   `DrugExplorer.DrugCatalog.Service` using the protected internal API, obtains
   embeddings through Ollama, and writes missing points to Qdrant. The
   chunk-generation logic and stable identifiers are reused from the existing
   backend. The worker no longer reads the monolith's database directly.
4. The status and final counters are available through
   `GET /indexing/jobs/{jobId}`. The old synchronous
   `/api/drugs/build-vector-index` endpoint remains unchanged.

### Reliability and current limitations

Creating a job and recording it for publication happen in one SQL row; sending to
Service Bus happens separately. If the API crashes between sending and marking the
job as published, the message may be sent again with the same `MessageId`. The
worker checks the job status, and Qdrant points have deterministic identifiers.
The SQL application lock serializes builds started by this worker, even after
redelivery. Do not run the old indexing endpoint at the same time: it does not use
this lock.

On failure, the worker logs the error, marks the job `RetryPending`, and retries
processing with an increasing delay. On the fifth delivery, it marks the job
`Failed` and sends the message to the dead-letter queue. Invalid messages go to
the DLQ immediately. A partial chunk-generation failure is not considered a
success. The message is acknowledged only after the result has been saved to SQL.

This is **at-least-once**, not exactly-once delivery. Duplicate `DrugIngested`
events re-fetch the current Catalog records and upsert the same deterministic
Qdrant point IDs. After all current chunks index successfully, the event path
deletes point IDs for sections that are empty across those records; if indexing
fails, stale points are left intact for the retry. An event with no matching
Catalog records does not delete points and is dead-lettered. The full-build path
still skips existing points and does not remove stale sections. The event
consumer dead-letters after five deliveries; use a full indexing job to
reconcile missed new-drug points while manual `DrugIngested` DLQ replay is not
available. For example, if the SQL connection is lost or the worker is offline
for a long time, the broker may move the message to the DLQ before the status is
updated; the job may then remain `Running` or `RetryPending`. Check the DLQ and
logs. The message lock is automatically renewed for up to 24 hours; longer
builds require a separate strategy. Counters reflect the latest attempt: chunks
written by an earlier attempt are counted as already existing. Manual DLQ replay
is available through the CLI described below; automatic replay and a retry
endpoint are not implemented.

## Prerequisites

- .NET 10 SDK and the adjacent `DrugExplorer` directory containing the existing
  backend source; the Catalog service reuses its tested `Application`,
  `Domain`, and `Infrastructure` logic without referencing monolith persistence.
- A local SQL Server database with the existing backend migrations applied.
  The Catalog service creates its own `DrugCatalog` schema on startup.
- A local Catalog API key shared by the Catalog service, indexing worker, and
  verification report. Supply it through `DrugCatalog__InternalApiKey`; do not
  commit it or share it in chat.
- Local Ollama (`nomic-embed-text`, vector size 768) and Qdrant
  (the `drug_chunks` collection, cosine distance, vector size 768). To run Qdrant
  and Ollama, use the shared instructions in the workspace root's
  `how_to_launch.md`.
- An Azure Service Bus namespace with two **regular queues without sessions**:
  `index-builds` for full indexing jobs and `drug-ingested` for Catalog events.
  Create or select them after confirming the subscription, region, tier, and
  costs. Set `Max delivery count` to at least 5; the TTL should cover the
  expected downtime. Grant Send to the Indexing API on `index-builds`, Send to
  the Catalog on `drug-ingested`, and Listen to the worker on both queues. Do
  not use a key with Manage permissions. The applications currently accept a
  Service Bus connection string, not an Azure identity. Do not put it in the
  repository or send it in chat.

### Create the queue manually in the Azure portal

When ready to connect Azure, first select a subscription, resource group, region,
and Service Bus tier in the portal, after checking the cost. Create a namespace or
open an existing one, then wait for deployment to complete. In the namespace,
open **Queues** → **+ Queue** and create `index-builds` and `drug-ingested`:
leave sessions disabled, set the maximum delivery count to at least 5, and
choose a TTL that accounts for the acceptable downtime. The worker listens to
both queues; the Catalog only publishes to `drug-ingested`.

For local runs, prepare SAS policies with minimum permissions for each process:
Send for the Indexing API on `index-builds`, Send for the Catalog on
`drug-ingested`, and Listen for the worker on both queues. Do not send
`DrugIngested` to `index-builds`, which expects `BuildIndexRequested`. Treat
connection strings as secrets and provide them only through the relevant process
environment. `ServiceBus__ConnectionString` may differ between the Indexing API,
Catalog, and worker because their permissions differ. Azure resources may incur
charges; this repository does not deploy them.

## Setup

Run commands from the `DrugExplorer.Microservices` directory in PowerShell. The
Catalog schema and outbox are initialized by `DrugExplorer.DrugCatalog.Service`.
After starting that service for the first time, backfill existing `dbo.Drugs`
records into the new schema with the idempotent script:

```powershell
sqlcmd -S localhost -d <database-name> -E -C -b -i .\scripts\migrate-drugs-to-catalog.sql
```

Run this before using Catalog search/seeding or starting indexing. The script
copies records by ID, skips duplicate OpenFDA IDs, and leaves the monolith's
`dbo.Drugs` table unchanged. It is safe to rerun before cutover to copy any
additional legacy rows.

Create the indexing jobs table in the same SQL Server database:

```powershell
sqlcmd -S localhost -d <database-name> -E -C -b -i .\scripts\indexing-jobs.sql
```

This example uses Windows authentication and trusts the local SQL certificate.
Substitute your server and authentication method. The script creates only
`dbo.IndexingJobs`; if you do not have DDL permissions, ask an administrator to
apply it. The Catalog connection and indexing job connection should point to the
same local database for this setup. The applications do not run the monolith's
migrations or apply the backfill script automatically.

Before starting, set the following variables in the Catalog service window:

```powershell
$env:ConnectionStrings__DrugCatalog = '<local SQL connection string>'
$env:DrugCatalog__InternalApiKey = '<local shared API key>'
$env:ServiceBus__ConnectionString = '<Catalog Send-only connection string>'
$env:ServiceBus__DrugIngestedQueueName = 'drug-ingested'
dotnet run --project .\src\DrugExplorer.DrugCatalog.Service --urls http://localhost:5050
```

Set the indexing variables in the Indexing API and worker windows:

```powershell
$env:ConnectionStrings__Indexing = '<local SQL connection string>'
$env:ServiceBus__ConnectionString = '<Service Bus connection string>'
$env:ServiceBus__QueueName = 'index-builds'
$env:ServiceBus__DrugIngestedQueueName = 'drug-ingested'
```

The Indexing API needs Send permission on `index-builds`. The worker needs
Listen permission on both queues; use the corresponding connection string when
starting each process. The Catalog publisher stays disabled if its Service Bus
connection string and `DrugIngestedQueueName` are both unset.

Set `DrugCatalog__InternalApiKey` to the same local key in the **worker**
environment; the Indexing API does not call the Catalog API. The worker's
`DrugCatalog:BaseUrl` defaults to `http://localhost:5050/`.

Do not save real values in project files, command history, or logs. The Catalog
SQL account needs read/write access to `DrugCatalog.Drugs` and
`DrugCatalog.DrugIngestedOutboxMessages`, plus DDL permissions for its first
startup. The indexing account needs read/write access to `dbo.IndexingJobs` and
permission to use `sp_getapplock`; it does not need direct access to drug tables.
Local provider configuration is in `src/DrugExplorer.Indexing.Worker/appsettings.json`;
do not change the embedding model without also creating a collection with the
corresponding vector size.

## Run and verify

Run the Catalog service as described above and leave it running. In another
window, start the indexing API:

```powershell
dotnet run --project .\src\DrugExplorer.Indexing.Service --urls http://localhost:5040
```

In a third window, with the indexing and Catalog API key variables:

```powershell
dotnet run --project .\src\DrugExplorer.Indexing.Worker
```

In a fourth window, create and check a job:

```powershell
$job = Invoke-RestMethod -Method Post -Uri http://localhost:5040/indexing/jobs
$job.jobId
Invoke-RestMethod "http://localhost:5040/indexing/jobs/$($job.jobId)"
```

Possible states are `Pending` (saved, waiting for the worker), `Running`,
`RetryPending`, `Completed`, and `Failed`. The `publishedAtUtc` field indicates
whether sending to the queue has been acknowledged. `Completed` means there were
no chunk errors in the latest attempt; if the Catalog contains no drug records, an empty
job will also complete successfully. Check the number of points in Qdrant and the
worker logs, not just the HTTP response.

`Indexing.Service` currently has no authentication and is intended only for the
local `localhost` interface. Do not expose it to the network. The Catalog's
internal page API requires the shared API key. If the indexing API is stopped,
already-sent messages are still processed by the worker, but new messages in the
outbox are not published until the API starts again. Job data is retained when
either process restarts.

## Verification report (Catalog vs. Qdrant)

`DrugExplorer.Indexing.VerificationReport` is a standalone CLI tool that compares
the expected number of Catalog chunks (using the same chunk-extraction logic as the
worker) with the actual number of points in Qdrant. It samples stored vectors to
check for invalid values (NaN/Infinity, zero vectors, or dimension mismatches) and
runs several reference similarity queries for a visual relevance check. This is
read-only diagnostics; it does not modify SQL or Qdrant.

Before running, ensure the Catalog service is running and set the shared API key
(SQL and Service Bus are not required):

```powershell
$env:DrugCatalog__InternalApiKey = '<local shared API key>'
```

Run with text output:

```powershell
dotnet run --project .\src\DrugExplorer.Indexing.VerificationReport
```

Run with JSON output (for scripts/CI):

```powershell
dotnet run --project .\src\DrugExplorer.Indexing.VerificationReport -- --json
```

The tool exits with code `0` if the chunk counts match and the sampled vectors are
healthy (`IsHealthy`); it exits with a non-zero code if there is a discrepancy,
invalid embeddings, or an incorrect vector dimension. Provider configuration
(`Qdrant`, `Ollama`) is read from
`src/DrugExplorer.Indexing.VerificationReport/appsettings.json` and must match
the worker's configuration, or the comparison will be invalid.

## Manual dead-letter replay

After investigating and fixing the cause, an operator can inspect up to the
first 100 available dead-letter messages and replay a selected indexing request.
The CLI is a local administrative tool, not an HTTP endpoint. It requires Listen
permission on the queue, plus read/write access to the indexing jobs and replay
ledger tables. Use an appropriately restricted operator credential; do not put
connection strings in source control or share them in chat.

First, apply the replay ledger script **once**, after `indexing-jobs.sql`, to the
same database used by `Indexing.Service` and the worker:

```powershell
sqlcmd -S localhost -d <database-name> -E -C -b -i .\scripts\indexing-dead-letter-replays.sql
```

In the operator's PowerShell window configure `ConnectionStrings__Indexing`,
`ServiceBus__ConnectionString`, and `ServiceBus__QueueName` as described above.
List messages without removing them:

```powershell
dotnet run --project .\src\DrugExplorer.Indexing.DeadLetterReplay -- list
```

After checking the sequence number, dead-letter reason and original job, replay
exactly that message:

```powershell
dotnet run --project .\src\DrugExplorer.Indexing.DeadLetterReplay -- replay <sequence-number>
```

Only a valid `BuildIndexRequested` matching an existing **Failed** job can be
scheduled. Invalid or unknown messages and jobs in other states are not removed.
In particular, a broker-dead-lettered job may still be `Running` or
`RetryPending` after an outage; investigate and reconcile it separately rather
than blindly replaying it. The CLI scans at most 100 available messages for up
to 15 seconds, temporarily locking and then releasing nonselected messages.
Other receivers can affect which messages are available; retry if necessary.
Messages beyond the first 100 must be handled in earlier batches. Malformed
messages require separate operator investigation.

The CLI creates a **new** job and message ID, retains the correlation ID, and
leaves the failed job unchanged. In one SQL transaction it saves the new
`Pending` job and a replay record, then completes the original DLQ message.
The replay ledger prevents duplicate new jobs for the same original job,
including if the process fails after the SQL commit but before DLQ completion.
If that happens, run replay again with the same sequence number; the existing
job is reused. Keep both the ledger and job rows for this guarantee. A
subsequent failure of the *new* job can itself be replayed as a new operation.

The CLI prints the new job ID. Leave `Indexing.Service` running to publish the
outbox and the worker running to process it, then check the new job through
`GET /indexing/jobs/{jobId}`. Scheduling does not mean indexing has completed.
The SQL transaction has an opt-in integration test; live Service Bus failure
and concurrency behavior still needs integration testing.

## Tests

```powershell
dotnet restore .\DrugExplorer.Microservices.sln --source https://api.nuget.org/v3/index.json
dotnet test .\DrugExplorer.Microservices.sln --no-restore
```

Automated tests do not require Azure Service Bus or live Azure services.
Verification of real delivery in Azure, DLQ state, and the complete flow through
live SQL/Ollama/Qdrant is done separately after resources are configured. Azure
OpenAI and Azure AI Search have not yet been implemented.

During builds, NuGet may warn about vulnerable transitive packages in the
existing `DrugExplorer.Persistence` project. The new worker's dependencies
include fixed versions of these packages, but the warning relates to building
the old project independently and requires a separate update.
