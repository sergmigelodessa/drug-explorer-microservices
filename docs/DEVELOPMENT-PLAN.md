# DrugExplorer Microservices Development Plan

## Purpose and scope

This repository is a standalone implementation of the DrugExplorer service
boundaries. Service hosts build from projects in this repository and do not
call or require unrelated applications at runtime. Do not add compatibility
routes or new product features as part of this plan.

- Keep application/domain code, service contracts, and persistence boundaries
  owned by this repository.
- Test the service APIs, adapters, event delivery, data ownership, and recovery
  behavior implemented here. Keep normal tests independent of live Azure.
- The [architecture plan](microservices-architecture-plan.md) describes the
  proposed service boundaries and Azure target. Six separately deployed services
  are not a goal in themselves: use an additional service, event, or framework
  only when it has a clear ownership or operational need.
- Local development uses Ollama/Qdrant. Azure OpenAI/Azure AI Search remain the
  target for Azure, but their adapters and deployment work do not block
  verifying local service behavior.

Statuses below distinguish **implemented** from **verified**. Existing unit and
component tests are useful evidence, but do not by themselves prove live
Service Bus delivery or service-to-service interoperability.

## Current status

| Area | Status | What exists / what is not yet verified |
|---|---|---|
| Contracts and local providers | 🟡 | Versioned indexing events, provider abstractions, Ollama and Qdrant adapters, and local tests exist. Azure adapters are not implemented. |
| Indexing API and worker | 🟡 | SQL-backed jobs/outbox, full-build and `DrugIngested` consumers, retry/DLQ handling, a report, and manual full-build DLQ replay exist. End-to-end broker behavior and service interoperability remain to be verified. |
| Drug Catalog | 🟡 | Search/seeding endpoints, the `DrugCatalog` schema, outbox, and protected worker API exist. Catalog-to-index event delivery and recovery need live verification. |
| Semantic search and RAG | 🟡 | One host serves both endpoints through local provider adapters; HTTP and provider-stub tests exist. Live provider behavior remains unverified. |
| Gateway | 🟡 | Local Gateway routes only configured Catalog/Semantic endpoints; other paths return 404. Stub routing tests exist; live downstream behavior remains unverified. |
| Analytics | ❌ | Not implemented and not in the current scope; do not add an Analytics service without a concrete requirement. |
| Azure deployment | ❌ | Azure AI adapters, production identity, deployment infrastructure, and operational setup remain future work. |

Catalog and semantic search use repository-owned application and domain code;
Catalog owns its OpenFDA client. The indexing worker reads Catalog records
through its protected API.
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
2. Verify indexing consistency and reconciliation, including changed or
   removed label sections, multiple records with the same drug key, and
   duplicate events. The full-build path skips existing points, whereas the
   event path refreshes non-empty chunks and deletes sections absent from all
   matching records after successful indexing; do not assume a full build repairs
   stale or removed chunks. Implement only corrections shown necessary to
   preserve intended data, without introducing a second indexing system.
3. Ensure event recovery is safe when a `DrugIngested` event arrives before its
   Catalog record is readable and is dead-lettered. Define and verify how the
   Catalog and Qdrant state is reconciled without introducing another indexing
   path.
4. Keep the Indexing API contract explicit: `POST /indexing/jobs` returns
   `202 Accepted` with a job ID; the Gateway does not expose it unless
   deliberately configured.
5. Add focused tests for service boundaries and failure cases not
   already covered, including duplicate delivery, malformed messages,
   cancellation, and recovery where applicable. Use existing tools and test
   doubles; do not duplicate existing business-rule tests without need.

**Exit:** the indexing workflows implemented in this repository are verified
across service boundaries; duplicates and failures have a safe recovery path.

## Phase 2 — Catalog and Gateway verification

### Implemented

- `DrugExplorer.DrugCatalog.Service` provides search and seeding endpoints,
  reuses existing normalizer, grouping, OpenFDA, and seeding code, and owns its
  `DrugCatalog` SQL schema.
- Catalog search persists new OpenFDA candidates in the Catalog; the Catalog
  outbox can emit `DrugIngested`. The worker uses protected paging and
  drug-key lookup endpoints rather than reading the Catalog tables directly.
- A local YARP Gateway routes the four configured Catalog/Semantic endpoints
  only. Other routes, including unimplemented endpoints, return 404. Routing
  tests use stub downstreams.

### Remaining

1. Verify Catalog search and seed validation, response shapes, errors, and
   persistence/outbox side effects against the Catalog service's own contract.
   Check behavior when event publication is disabled or unavailable.
2. Verify Catalog and Qdrant consistency, including updates, duplicate events,
   missing records, and recovery after dependency failures.
3. Verify that the Gateway routes only configured endpoints, preserves request
   paths/query/body, and returns 404 for paths it does not serve.
4. Maintain the repository-owned copies of the existing tested logic without
   rewriting business behavior.

**Exit:** Catalog and Gateway contracts work as documented, Catalog owns its
data, and Catalog-to-index recovery is verified.

## Phase 3 — Verify semantic search and RAG

Semantic search and RAG are served together by the Semantic host. Keep them
within this service boundary unless an independent deployment or scaling need
is demonstrated.

### Implemented

- The semantic service hosts both routes, adapts the local providers to the
  existing search and RAG implementations, and has HTTP-level tests using stubs.
- The service builds against repository-owned application/domain code and does
  not require another application's runtime.

### Remaining

1. Verify the Semantic host's request validation, response mapping, errors, and
   behavior through the local Gateway and configured providers.
2. Preserve semantic grouping by `DrugKey`, best-chunk selection, RAG's
   similarity threshold (`0.35`), source attribution, and no-context fallback.
3. Keep request/response calls synchronous over HTTP where services are
   separate. Start with the simplest viable deployment; split RAG from semantic
   search only when independent ownership, deployment, or scaling justifies it.
4. Verify integration with the existing local vector/AI adapters and add
   targeted contract and end-to-end checks for service boundaries.

**Exit:** the Semantic host's search and RAG behavior is verified through its
documented service contract and local Gateway.

## Phase 4 — Optional capabilities

1. Do not add Analytics, extra event types, separate RAG deployment, or other
   capabilities without a concrete product or operational requirement.
2. Keep the current local service set small; deploy or split services only when
   there is an identified ownership, scaling, or operational need.

**Exit:** no additional capability is added without an explicit requirement.

## Operational and Azure readiness

Apply the minimum appropriate to the stage, rather than blocking local
local service verification on a full production platform:

- **Local verification:** use existing logs, job status, runbook, and
  verification tools. Add focused diagnostics where they are needed to identify
  failures; do not add a worker HTTP server solely to expose a health endpoint.
- **Before network exposure:** secure the currently unauthenticated Indexing
  API and service-to-service traffic, protect secrets, provide appropriate
  health/readiness checks, and make failures visible.
- **Before Azure deployment:** implement the required Azure OpenAI and Azure AI
  Search adapters, validate provider mappings and behavior, and choose
  appropriate identity, least-privilege access, infrastructure provisioning,
  monitoring, and deployment automation. Confirm region, quotas, and cost.
  Managed identity, Key Vault, Bicep/Terraform, and Azure Monitor are deployment
  choices to apply as appropriate, not prerequisites for local development.
- Baseline performance measurements, distributed tracing, automated DLQ
  replay, extra event types, and separate per-service pipelines are useful only
  when justified by deployment or operational requirements. Do not build them
  merely to satisfy a service count or a checklist.

## Next step

Verify the implemented local vertical slice: Catalog persistence/outbox →
`DrugIngested` → worker → Qdrant, including duplicate delivery and a recovery
case. Then exercise the full-build job API and Semantic host with configured
local providers. Keep live Service Bus checks opt-in; Azure provider adapters
and deployment remain separate future work.

## References

- [Architecture plan](microservices-architecture-plan.md)
- [Local indexing setup and limitations](local-indexing.md)
- [Architecture diagrams](microservices-architecture-diagrams.md)
- [Azure Service Bus guide](microservices-azure-service-bus-guide.md)
- [Quick reference](MICROSERVICES-QUICK-REFERENCE.md)
