# DrugExplorer Microservices Development Plan

This document expands the migration phases in
[microservices-architecture-plan.md](microservices-architecture-plan.md) based on
the current state of the code in `src/` and `tests/`, as well as runtime details
from [local-indexing.md](local-indexing.md). It does not replace the migration
plan; it breaks that plan down into tasks and readiness criteria. Update this
document as tasks are completed and service boundaries change.

## How to read this plan

- Statuses: ✅ complete, 🟡 partially complete, ❌ not started.
- Each phase includes what is already in place, what remains, specific tasks, and
  exit criteria.
- The target architecture (6 services) and provider profiles (Ollama/Qdrant
  locally, Azure OpenAI/Azure AI Search in Azure) remain unchanged; see
  [microservices-architecture-plan.md](microservices-architecture-plan.md#2-target-architecture).

---

## Phase summary

| Phase | Name | Status | Key outcome |
|---|---|---|---|
| 0 | Baseline and contracts | 🟡 Partial | Event contracts and metrics are partially in place |
| 1 | Asynchronous indexing | 🟡 Partial | Full-build and DrugIngested consumers are implemented; operational hardening and integration tests remain |
| 2 | Drug Catalog and Search | 🟡 Partial | Catalog API and owned SQL schema exist; legacy traffic cutover remains |
| 3 | Semantic Search and RAG | ❌ Not started | Extract Semantic Search and RAG as separate services |
| 4 | Analytics and retirement | ❌ Not started | Event-driven projections and retirement of old monolith paths |

---

## Phase 0 — Baseline and contracts

### What is already in place

- ✅ Documentation of current backend behavior:
  [doc-backend.md](../../DrugExplorer/doc-backend.md) describes endpoints, data
  flows, configuration, and troubleshooting.
- ✅ Versioned message contracts: `BuildIndexRequested` and `DrugIngested` in
  `src/DrugExplorer.Contracts`, covered by serialization tests
  (`tests/DrugExplorer.Contracts.Tests`).
- ✅ Provider-neutral interfaces (`IEmbeddingService`,
  `IChatCompletionService`, `IVectorStore`, `IVectorIndexWriter`) in
  `src/DrugExplorer.ProviderAbstractions`.

### What remains

- ❌ Correlation IDs, structured logs, and health checks for `Indexing.Service` /
  `Indexing.Worker` independent of the monolith (currently only basic logging is
  available).
- ❌ Baseline latency/error metrics for comparison before and after each service
  migration.
- ❌ Confirmed Azure Service Bus, Azure AI Search, and Azure OpenAI cost/region
  constraints; `local-indexing.md` currently contains only recommendations
  ("create these manually in the Azure portal after confirming the subscription
  and tier").

### Tasks

1. Add a correlation ID (for example, through `DrugExplorer.Indexing.Shared`)
   and propagate it through `IndexingJobs` → Service Bus message → worker logs.
2. Add a `/health` endpoint to `Indexing.Service` (SQL check) and
   `Indexing.Worker` (Service Bus/Qdrant/Ollama check).
3. Record baseline metrics for the monolith's `/build-vector-index` endpoint
   (duration, `ChunksFailed`) for later comparison with the worker
   implementation.

### Exit criteria

- Event contracts are agreed upon and covered by tests (✅ already complete for
  `Contracts`).
- Baseline latency and error metrics are available at least for indexing.

---

## Phase 1 — Asynchronous indexing (current focus)

Phase 1 is substantially implemented. The following is a detailed breakdown of
the migration plan (section 6, Phase 1) and the implementation described in
`local-indexing.md`.

### What is complete

| Plan item | Status | Details |
|---|---|---|
| Extract ingestion/build-index into a worker | ✅ | `src/DrugExplorer.Indexing.Worker` reads paged records through the Catalog API, embeds through Ollama, and writes to Qdrant |
| `BuildIndexRequested` and `DrugIngested` messages | ✅ | The worker consumes full-build requests and DrugIngested events from separate queues; both the monolith and Catalog can publish DrugIngested through transactional outboxes |
| Idempotency | ✅ | Deterministic Qdrant point IDs plus a SQL application lock (`sp_getapplock`) serialize builds for the same job |
| Retry with backoff | ✅ | The worker marks the job `RetryPending` and retries with an increasing delay |
| Dead-letter handling | ✅ | On the 5th delivery, the job is marked `Failed` and the message goes to the DLQ; invalid messages go to the DLQ immediately |
| Outbox for event publication | ✅ | `Indexing.Service` writes jobs to SQL; the Catalog writes `DrugIngested` rows in its own schema. Background publishers send messages and mark them published |
| HTTP compatibility with the old endpoint | ✅ | The monolith's old `/api/drugs/build-vector-index` endpoint remains unchanged; the new API adds `POST /indexing/jobs` + `GET /indexing/jobs/{jobId}` |

### What remains (specific gaps)

1. **Transitional dependency on the monolith** — the worker no longer references
   `DrugExplorer.Persistence` or reads `dbo.Drugs`; it gets records from the
   Catalog's protected paged HTTP API. The Catalog's search/seeding business logic
   still reuses the monolith's `Application`, `Domain`, and `Infrastructure`
   projects, while its database schema is service-owned. Status:
   - ✅ Chunking logic (`DrugChunks.BuildPointId`, label-section extraction,
     `DrugChunkType`) has been moved into `DrugExplorer.Indexing.Core` as a
     standalone copy without a monolith reference (`IDrugRecordRepository` /
     `DrugRecord` replaced `IMedicamentRepository` / `Drug` from
     `Application`/`Domain`); `Indexing.Core.csproj` no longer references
     `DrugExplorer.Application`.
   - ✅ `DrugExplorer.DrugCatalog.Service` owns the `DrugCatalog` schema. The
     idempotent `scripts/migrate-drugs-to-catalog.sql` backfills legacy rows.
   - ❌ The monolith remains a legacy writer to `dbo.Drugs` until traffic and
     ingestion are cut over; re-run the backfill before cutover to capture later
     legacy writes.
2. **`DrugIngested` consumer implemented; live broker verification remains** —
   producers are in place: the monolith's
   `MedicamentRepo.InsertAsync`/`AddRangeAsync` (called by
   `MedicamentSeedService`, i.e. Process 1, "OpenFDA → SQL", not by
   `DrugKnowledgeIngestionService`, which is a separate legacy ingestion
   mechanism during search) writes a row to `DrugIngestedOutboxMessages` in the
   same `SaveChangesAsync`; the background `DrugIngestedOutboxPublisher`
   (`DrugExplorer.Infrastructure.Messaging`) publishes `DrugIngested` to Service
   Bus and marks the row as published. The
   new Catalog service also publishes its own outbox entries. Publication is
   enabled only when
   `ServiceBus:ConnectionString`/`ServiceBus:DrugIngestedQueueName` are set;
   otherwise, events accumulate in the outbox. `Indexing.Worker` now consumes
   events from its separately configured queue, retrieves matching records
   through the Catalog's protected internal API, and refreshes deterministic
   Qdrant points. Duplicate delivery repeats the same upserts; failures are
   retried and eventually dead-lettered. Live Service Bus delivery, outage, and
   DLQ behavior still require environment-level testing. Events produced by the
   legacy monolith can only be consumed after their matching records exist in
   the Catalog; unmatched events are dead-lettered rather than acknowledged.
3. **Verification report** (an item from `qdrant-migration.md`): compare Catalog
   vs. Qdrant counts, check for invalid
   embeddings, and run sample similarity queries.
   - ✅ Complete: `VerificationReportBuilder` (`DrugExplorer.Indexing.Core`)
     compares the expected number of Catalog chunks with the number of Qdrant points
     (`IVectorStore.CountAsync`), samples vectors through
     `IVectorIndexInspector`/`QdrantVectorIndexInspector` for malformed
     embeddings and dimension mismatches, and runs several reference similarity
     queries. `DrugExplorer.Indexing.VerificationReport` is a CLI that prints a
     report (text or `--json`) and returns a non-zero exit code if there is a
     discrepancy.
4. **Manual DLQ replay implemented** — a CLI schedules a new indexing job via the
   SQL outbox after validating the selected message and original failed job.
   The original remains in history. SQL behavior has an opt-in integration test;
   live Service Bus testing remains outstanding. Automatic replay is not implemented.
5. **No authentication** on `Indexing.Service` — it is designed for "localhost only",
   but authentication must be added before any network access, even within a VPN.
6. **Service Bus connection string instead of managed identity** —
   `local-indexing.md` explicitly documents this current limitation.
7. **No integration tests** for duplicate delivery, transient Service Bus/SQL
   failures, poison messages, or cancellation — section 8 of the plan requires
   these; `tests/` currently contains only unit/component tests using local
   fakes.
8. **No monitoring** of queue depth/age, retries, or dead letters — there is no
   Application Insights/Azure Monitor integration.

### Phase 1 tasks (in priority order)

1. ✅ Extract chunking/embedding pipeline from the monolith into `Indexing.Core`
   without references to `DrugExplorer.Application`/`Domain` — complete:
   `Indexing.Core` contains its own `DrugRecord`, `DrugChunkType`, `DrugChunks`,
   and `IDrugRecordRepository`. `Indexing.Worker` implements the repository
   through the protected Catalog HTTP API.
2. ✅ Publish and consume `DrugIngested` — the monolith's `MedicamentRepo` and
   the Catalog service write outbox rows in the same transaction as the `Drug`
   insert; configured publishers send the event to Service Bus. The worker now
   consumes events from a dedicated queue, indexes matching Catalog records,
   and upserts deterministic Qdrant points. Live Service Bus delivery and
   failure-path integration testing remain outstanding.
3. ✅ Implement a verification report (Catalog count vs. Qdrant count, sample
   similarity) as a separate endpoint or CLI script — complete as a CLI tool
   (`DrugExplorer.Indexing.VerificationReport`). This avoids adding an
   unprotected HTTP endpoint to `Indexing.Service` (see item 5 above regarding the
   lack of authentication) and avoids adding a transitional monolith dependency
   solely for diagnostics.
4. ✅ Add DLQ replay (manually triggered; automation is not required). The
   `DrugExplorer.Indexing.DeadLetterReplay` CLI uses a SQL replay ledger and the
   existing outbox. Live Service Bus integration testing remains outstanding.
5. Add health checks and structured logging with correlation IDs.
6. Write integration tests: duplicate messages, SQL/Service Bus unavailable
   during processing, malformed message → DLQ, cancellation of a long-running
   job, and Catalog outbox → DrugIngested consumer delivery.
7. Switch Service Bus authentication to managed identity (relevant only for an
   actual Azure deployment; can be deferred for a strictly local-only setup).

### Exit criteria (made specific from the plan)

- [x] Indexing runs in a separate worker process and does not block the API.
- [x] Reprocessing the same job does not create duplicate points in Qdrant.
- [x] The worker has no project reference to the monolith.
- [x] `DrugIngested` is published and consumed by Indexing.Worker; live Service
  Bus integration verification remains outstanding.
- [x] A Catalog/Qdrant consistency verification report is available.
- [ ] Integration tests cover retry/DLQ/cancellation.
- [ ] Health checks and basic queue metrics are available.

---

## Phase 2 — Drug Catalog and Search

### Goal

Extract the drug catalog and OpenFDA ingestion into a separate service with its
own schema in the shared SQL Server database, while preserving the `/search` HTTP
contract for clients.

### Current implementation

- 🟡 `DrugExplorer.DrugCatalog.Service` exposes the compatible
  `GET /api/drugs/search` and `POST /api/drugs/seed-medicaments` endpoints. It
  reuses the existing tested normalizer, grouping, OpenFDA client/mapping, and
  seeding implementation; the API response shape and validation limits are
  preserved.
- ✅ Catalog records and the `DrugIngested` outbox are stored in the dedicated
  `DrugCatalog` schema. The Catalog's `/internal/drugs` endpoint is API-key
  protected and provides stable paging for the indexing worker.
- ✅ The worker and verification CLI read through the Catalog API and no longer
  reference the monolith's Persistence project.
- ❌ The old monolith still serves its own search/seeding routes and writes to
  `dbo.Drugs`. The Gateway/traffic cutover and retirement of those legacy writes
  remain pending. The schema backfill script can be rerun before cutover.

### Prerequisites from Phase 1

- Chunking/ingestion logic must no longer live only in the monolith (see Phase 1,
  task 1).
- `DrugIngested` must already be published by at least one producer.

### Tasks

1. ✅ Create a service-owned `DrugCatalog` schema and an idempotent backfill from
   `dbo.Drugs`; move the worker to the Catalog's protected paged API.
2. 🟡 Expose the existing search and seed behavior from
   `DrugExplorer.DrugCatalog.Service`. Business logic is currently reused from
   the monolith projects to avoid a second implementation; remove these project
   references after the shared code is extracted into a neutral library.
3. ✅ Publish `DrugIngested` from the Catalog's transactional outbox after the
   Catalog record commit.
4. ✅ Use a dedicated schema while SQL Server remains shared infrastructure.
5. ❌ Route existing client traffic through the Gateway, shadow-compare responses,
   then stop monolith writes to `dbo.Drugs`.

### Exit criteria

- `/search` behavior matches the monolith's response contract.
- The Catalog service owns the `DrugCatalog` schema; no other component writes
  directly to its `Drugs` table.
- After traffic cutover, `DrugIngested` is published by the Catalog rather than
  by the monolith.

---

## Phase 3 — Semantic Search and RAG

### Goal

Extract query embedding and vector retrieval (Semantic Search) and, if there is a
separate scaling need, answer generation (RAG Answering). Both remain synchronous
HTTP services, not Service Bus flows, because the client needs an immediate
response.

### Tasks

1. Extract `ISemanticSearchService` into a separate service with a stable HTTP
   contract; preserve grouping by `DrugKey` and the "best chunk per drug" logic.
2. Decide whether RAG needs to be a separate service or can call Semantic Search
   over HTTP from the same process as the Catalog/Gateway. The criterion is
   whether deployment/scaling needs are independent.
3. Preserve the `similarity >= 0.35` threshold and RAG fallback behavior when no
   context is available (do not hallucinate).
4. Add timeouts, cancellation, and dependency health checks (Qdrant/Ollama, then
   Azure AI Search/Azure OpenAI).
5. Add Azure adapters for `IVectorStore`/`IEmbeddingService`/
   `IChatCompletionService` at this phase or later. Per the plan, this is a
   separate task that does not block running services locally.

### Exit criteria

- API compatibility and grounding behavior are confirmed by integration tests.
- Semantic Search and RAG do not depend on Catalog internals (only through APIs).

---

## Phase 4 — Analytics and monolith retirement

### Goal

Build analytics read models from events (`SearchCompleted`,
`RagAnswerCompleted`, `SeedingCompleted`), then gradually retire the corresponding
monolith paths.

### Tasks

1. Add publication of `SearchCompleted`/`RagAnswerCompleted` from the new
   services (Catalog/Semantic Search/RAG) through a topic with an Analytics
   subscription.
2. Implement an Analytics service that builds projections from these events
   without a synchronous dependency on user-facing requests.
3. Compare the projections with the monolith's current `/analytics` endpoint.
4. Gradually shift traffic (feature flag / partial rollout), monitor errors and
   latency, and keep a rollback path.
5. Remove obsolete monolith paths only after data and traffic have been
   reconciled.

### Exit criteria

- Each extracted service can be deployed independently and is observable
  (metrics/logs/tracing).
- Old monolith paths are retired without loss of data or functionality.

---

## Cross-cutting infrastructure (needed by Phases 2–4; does not block Phase 1)

- Azure AI Search / Azure OpenAI adapters behind the existing interfaces.
- Azure Key Vault + managed identity instead of connection strings.
- Application Insights / Azure Monitor: tracing, dependency telemetry, alerts.
- Bicep/Terraform for Service Bus, SQL, AI Search, OpenAI, identities, and
  networking.
- CI/CD per service: health probes, resource limits, rollout/rollback.

## References

- [Migration plan](microservices-architecture-plan.md) — the source plan from
  which these phases were derived.
- [Architecture diagrams](microservices-architecture-diagrams.md) — target and
  current diagrams.
- [Local indexing](local-indexing.md) — actual implementation and Phase 1
  limitations.
- [Azure Service Bus guide](microservices-azure-service-bus-guide.md) —
  publisher/consumer examples.
- [Quick reference](MICROSERVICES-QUICK-REFERENCE.md) — concise overview.
