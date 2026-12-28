# DrugExplorer Microservices Development Plan

## Purpose and scope

The existing [DrugExplorer backend](../../DrugExplorer/doc-backend.md) is the
reference implementation: its functionality already works and is tested.
This project migrates that functionality and adds only the service boundaries,
communication, and infrastructure needed to run it as microservices. It is
not a redesign of drug search, seeding, indexing, semantic search, or RAG.

- Preserve the monolith's public behavior and reuse its tested code where
  practical. The required application and domain code now belongs to this
  repository so the services can build without the monolith projects.
- Test new boundaries, adapters, data migration, and behavior changed by the
  migration. Reuse existing business-rule tests rather than duplicating the
  entire monolith test suite.
- Keep the monolith available until each replacement is verified and traffic can
  be rolled back. Do not remove working paths or data prematurely.
- The [architecture plan](microservices-architecture-plan.md) describes the
  proposed service boundaries and Azure target. Six separately deployed services
  are not a goal in themselves: use an additional service, event, or framework
  only when it has a clear ownership or operational need.
- Local development uses Ollama/Qdrant. Azure OpenAI/Azure AI Search remain the
  target for Azure, but their adapters and deployment work do not block verifying
  the local migration.

Statuses below distinguish **implemented** from **verified**. Existing unit and
component tests are useful evidence, but do not by themselves prove live
Service Bus delivery, data reconciliation, or public API compatibility.

## Current status

| Area | Status | What exists / what is not yet verified |
|---|---|---|
| Contracts and local providers | 🟡 | Versioned indexing events, provider abstractions, Ollama and Qdrant adapters, and local tests exist. Azure adapters are not implemented. |
| Indexing API and worker | 🟡 | SQL-backed jobs/outbox, full-build and `DrugIngested` consumers, retry/DLQ handling, a report, and manual full-build DLQ replay exist. End-to-end broker behavior and migration compatibility remain to be verified. |
| Drug Catalog | 🟡 | Search/seeding endpoints, the `DrugCatalog` schema, outbox, protected worker API, and backfill script exist. Search side effects and cutover are not yet verified against the monolith. |
| Semantic search and RAG | 🟡 | A separate host reuses monolith logic through local provider adapters; HTTP and provider-stub tests exist. Live provider and public routing verification remain. |
| Gateway and traffic cutover | 🟡 | A local gateway routes Catalog and semantic requests to their services and remaining drug routes to the monolith; stub-based routing tests exist. Live compatibility, data reconciliation and cutover/rollback remain unverified. |
| Analytics | ❓ | The older plans mention `/analytics`, but the current monolith controller has no such endpoint and the `RemoveSearchHistory` migration removes its table. Confirm actual requirements before planning any analytics service. |
| Azure deployment | ❌ | Azure AI adapters, production identity, deployment infrastructure, and operational setup remain future work. |

Catalog and semantic search use repository-owned application and domain code;
Catalog owns its OpenFDA client. The indexing worker reads Catalog records
through its protected API and does not reference monolith Persistence.
The [local indexing runbook](local-indexing.md) describes configuration and
operational limitations. The latest local test run passed with one opt-in SQL
integration test skipped; it did not verify live Service Bus.

## Phase 1 — Verify the existing indexing slice

### Implemented

- The indexing API accepts full-build jobs and publishes
  `BuildIndexRequested` through a SQL-backed outbox; the worker reads Catalog
  pages and indexes them using Ollama and Qdrant.
- The Catalog can publish `DrugIngested` from its transactional outbox. The
  worker consumes it on a separate queue, fetches Catalog records by drug key,
  and upserts deterministic point IDs. Contract serialization, Catalog outbox
  persistence, and worker message handling have local tests.
- Job state, retries, DLQ handling, a Catalog/Qdrant verification CLI, and
  manual replay for **full-build** dead letters are implemented.

### Remaining

1. **Verify the complete flow** using the configured local dependencies and
   Service Bus: Catalog insert → outbox → event → worker → Qdrant. Check
   duplicate delivery and a representative dependency failure/retry or DLQ path;
   verify actual behavior rather than assuming it from fakes. Live broker
   verification is an explicit manual or opt-in check and must not make the
   normal test suite depend on Azure.
2. Verify indexing compatibility and reconciliation, including changed or
   removed label sections, multiple records with the same drug key, and
   duplicate events. The full-build path skips existing points, whereas the
   event path refreshes non-empty chunks and deletes sections absent from all
   matching records after successful indexing; do not assume a full build repairs
   stale or removed chunks. Implement only corrections shown necessary to
   preserve intended data, without introducing a second indexing system.
3. Address migration-specific data safety before cutover: events from the
   monolith can arrive before their records are in Catalog and are then
   dead-lettered; the backfill inserts missing rows but does not update existing
   ones. Define and verify a reconciliation/cutover procedure that prevents
   lost or stale data and accounts for both writers and rollback.
4. Preserve the existing `POST /api/drugs/build-vector-index` behavior until an
   explicit compatibility decision is made. The monolith currently returns
   completed counters synchronously; `POST /indexing/jobs` returns `202` and a
   job ID and is **not** an equivalent public contract. Any change to that
   client-visible behavior requires an explicit decision and client updates.
5. Add focused tests for actual migration boundaries and failure cases not
   already covered, including duplicate delivery, malformed messages,
   cancellation, and recovery where applicable. Use existing tools and test
   doubles; do not rebuild the monolith's unit-test suite.

**Exit:** the existing indexing workflows and their intended results are
verified across service boundaries; duplicates and failures have a safe
recovery path; the existing public contract is preserved or a change is
explicitly agreed.

## Phase 2 — Catalog, routing, and safe cutover

### Implemented

- `DrugExplorer.DrugCatalog.Service` provides search and seeding endpoints,
  reuses existing normalizer, grouping, OpenFDA, and seeding code, and owns its
  `DrugCatalog` SQL schema.
- Catalog search persists new OpenFDA candidates in the Catalog; the Catalog
  outbox can emit `DrugIngested`. The worker uses protected paging and
  drug-key lookup endpoints rather than reading the Catalog tables directly.
- The monolith still serves its own routes and writes `dbo.Drugs`. The
  idempotent backfill script copies missing records to the Catalog; it is not
  an ongoing synchronization mechanism.
- A local YARP gateway routes the migrated public endpoints to Catalog and
  semantic services, with other `/api/drugs` routes forwarded to the monolith.
  Routing tests use stub downstreams; this is not a verified cutover.

### Remaining

1. Compare existing search and seed request validation, response shapes,
   errors, and side effects with the monolith. In particular, monolith search
   triggers bounded background knowledge ingestion; Catalog search persists
   candidates and relies on event-driven indexing instead. Verify that the
   resulting search-to-index behavior meets the existing functional need,
   including when publication is disabled or dependencies are unavailable.
2. Reconcile Catalog and monolith data and implement the agreed safe cutover
   procedure from Phase 1. Do not assume rerunning the insert-only backfill
   captures changes to already-copied records.
3. Compare representative responses through the Gateway against the monolith
   before routing clients; verify timeouts and a clear rollback path. Stop
   legacy writes only after the data and new path are reconciled.
4. Maintain the repository-owned copies of the existing tested logic without
   rewriting business behavior.

**Exit:** Catalog search and seeding preserve the agreed existing behavior,
Catalog owns its data, and traffic can be routed and rolled back without data
loss.

## Phase 3 — Migrate semantic search and RAG

The monolith already implements semantic search and grounded answers. Reuse
these implementations and tests as the starting point; adapt their dependencies
and HTTP hosting to the selected service boundaries rather than rewriting the
algorithms.

### Implemented

- The semantic service hosts both routes, adapts the local providers to the
  existing search and RAG implementations, and has HTTP-level tests using stubs.
- The service builds against repository-owned application/domain code and does
  not call the monolith API.

### Remaining

1. Verify the existing `/api/drugs/semantic-search` and
   `/api/drugs/custom-question` contracts, validation, result mapping, and
   errors. Route through the selected public entry point.
2. Preserve semantic grouping by `DrugKey`, best-chunk selection, RAG's
   similarity threshold (`0.35`), source attribution, and no-context fallback.
3. Keep request/response calls synchronous over HTTP where services are
   separate. Start with the simplest viable deployment; split RAG from semantic
   search only when independent ownership, deployment, or scaling justifies it.
4. Verify integration with the existing local vector/AI adapters and add
   targeted contract and end-to-end checks for migrated boundaries.

**Exit:** the existing semantic-search and RAG behavior is available through
the public API and verified against the monolith.

## Phase 4 — Retirement and optional analytics

1. After each capability is verified and traffic is safely routed, retire only
   its obsolete monolith path. Reconcile data and retain an appropriate rollback
   path until retirement is safe.
2. Confirm whether an analytics capability is actually required. The current
   monolith controller does not expose `/analytics`, despite older
   documentation. If it is required, first identify its real source and
   expected behavior; only then choose an implementation. Event-driven
   projections, extra event types, and a separate Analytics service are not
   automatic migration requirements.

**Exit:** agreed existing functionality remains available after migration, and
obsolete paths are removed only when their data and traffic are safely handled.

## Operational and Azure readiness

Apply the minimum appropriate to the stage, rather than blocking local
functional migration on a full production platform:

- **Local verification:** use existing logs, job status, runbook, and
  verification tools. Add focused diagnostics where they are needed to identify
  failures; do not add a worker HTTP server solely to expose a health endpoint.
- **Before network exposure or cutover:** secure the currently unauthenticated
  Indexing API and service-to-service traffic, protect secrets, provide
  appropriate health/readiness checks, failure visibility, and a tested
  recovery/rollback procedure.
- **Before Azure deployment:** implement the required Azure OpenAI and Azure AI
  Search adapters, validate provider mappings and behavior, and choose
  appropriate identity, least-privilege access, infrastructure provisioning,
  monitoring, and deployment automation. Confirm region, quotas, and cost.
  Managed identity, Key Vault, Bicep/Terraform, and Azure Monitor are deployment
  choices to apply as appropriate, not prerequisites for local migration.
- Baseline performance measurements, distributed tracing, automated DLQ
  replay, extra event types, and separate per-service pipelines are useful only
  when justified by deployment or operational requirements. Do not build them
  merely to satisfy a service count or a checklist.

## Next step

Compare Gateway responses and side effects with the monolith, and resolve
indexing-contract compatibility and data reconciliation before cutover. Live
Catalog → `DrugIngested` → worker → Qdrant verification and recovery checks,
Azure Service Bus creation, and Azure deployment are deferred to the final
stage; they remain required before cutover. Resolve data and rollback risks
before retiring the old path.

## References

- [Migration and target architecture](microservices-architecture-plan.md)
- [Local indexing setup and limitations](local-indexing.md)
- [Current monolith behavior](../../DrugExplorer/doc-backend.md) — verify older
  documentation against current source where they differ.
- [Architecture diagrams](microservices-architecture-diagrams.md)
- [Azure Service Bus guide](microservices-azure-service-bus-guide.md)
- [Quick reference](MICROSERVICES-QUICK-REFERENCE.md)
