# DrugExplorer Microservices Architecture Plan

## 1. Current service solution

The .NET 10 solution contains independently hosted Catalog, Semantic, Gateway,
Indexing API, and Indexing Worker processes, plus provider adapters and
verification/replay command-line tools. The service hosts build from projects
in this repository and do not require another application's projects at
runtime.

The provider-neutral interfaces are `IEmbeddingService`,
`IChatCompletionService`, `IVectorStore`, and `IVectorIndexWriter`. Qdrant and
Ollama are for local development and local testing only; they are not Azure
deployment targets.

The configured service APIs are Catalog search/seeding, Semantic
search/custom-question, and asynchronous indexing jobs/status. Analytics is
not implemented or in the current scope.

### Implemented in this repository

The following is the current code, not the target architecture:

- `DrugExplorer.Gateway.Service` is a local YARP reverse proxy. It forwards
  `GET /api/drugs/search` and `POST /api/drugs/seed-medicaments` to Catalog;
  `GET /api/drugs/semantic-search` and `POST /api/drugs/custom-question` to the
  Semantic host. Other paths, including `POST /api/drugs/build-vector-index`
  and `/indexing/jobs`, return 404 unless explicitly configured.
- `DrugExplorer.DrugCatalog.Service` owns a `DrugCatalog` SQL schema, serves
  search/seeding endpoints, and can publish versioned `DrugIngested` events
  from a SQL outbox. Its protected internal API serves Catalog records to the
  worker.
- `DrugExplorer.Semantic.Service` hosts both semantic search and RAG endpoints
  in one process. It uses repository-owned application/domain logic and the
  local Ollama/Qdrant adapters.
- `DrugExplorer.Indexing.Service` accepts full-build jobs at
  `POST /indexing/jobs`, persists job/outbox state in SQL, publishes
  `BuildIndexRequested`, and serves job status. `DrugExplorer.Indexing.Worker`
  consumes `BuildIndexRequested` and `DrugIngested` from separate Service Bus
  queues, reads Catalog through its protected API, and writes vectors to Qdrant.
  The worker also includes retry/DLQ handling; a CLI supports manual replay of
  full-build dead letters.
- `DrugExplorer.Indexing.VerificationReport` compares expected Catalog chunks
  with Qdrant and checks sampled vector health. Provider-neutral interfaces,
  versioned event contracts, and repository-owned shared application/domain
  code are also present.

The Gateway's tests prove route selection against stub downstreams, not live
service interoperability. Service Bus, SQL, Ollama, and Qdrant integration
still needs live verification. Azure AI Search/Azure OpenAI adapters, Azure
deployment automation, and Analytics are not implemented. See
[the development plan](DEVELOPMENT-PLAN.md) and [local indexing](local-indexing.md)
for status and limitations.

## 2. Target architecture

Keep the service hosts independently buildable and limited to the APIs and
workers implemented in this repository. Do not add a fallback to another
application or split a service without a clear ownership or scaling need.

### Proposed services

1. **API Gateway** — route explicitly configured HTTP requests to service hosts. Leave unsupported routes unconfigured so they return 404.
2. **Drug Catalog and Search** — own drug records and OpenFDA search/ingestion. Keep search requests synchronous over HTTP because callers need the results immediately.
3. **Knowledge Indexing Worker** — own chunk creation, embedding generation, and vector-index writes. Run long-running indexing and seeding work asynchronously.
4. **Semantic Search** — own query embedding and vector retrieval.
5. **RAG Answering** — own retrieval, relevance filtering, prompt construction, and answer generation. It may call the semantic-search API synchronously where a response is required.
6. **Analytics** — consume integration events and own analytics read models. Extract this only if analytics needs independent scaling or isolation.

Do not create a separate deployment for every class or endpoint by default. Keep the current layered projects as implementation boundaries while measuring the cost and benefits of each extraction.

## 3. Service boundaries and data ownership

- Assign each service one authoritative data store. Other services must use its API or published events rather than reading or writing its tables directly.
- Start by isolating ownership in the existing SQL Server deployment if separate databases are not yet practical; move to separate databases as services are extracted.
- The Drug Catalog owns drug source records. The Knowledge Indexing Worker owns indexing job state and its SQL metadata. A provider-neutral vector-search abstraction hides the selected store.
- Analytics owns its projections and must not become a dependency for user-facing search or RAG requests.
- Use versioned API contracts and integration-event schemas; avoid sharing persistence entities across services.

## 4. Local and Azure AI/vector providers

| Runtime | Embeddings and chat | Vector search and indexing | Test scope |
|---|---|---|---|
| Local development | Ollama | Qdrant | Run unit and integration tests locally against local dependencies |
| Azure deployment | Azure OpenAI Service | Azure AI Search | Keep tests local; do not require live Azure services |

Keep both provider sets behind the microservices repository's provider-neutral abstractions. The current dependency-injection registration supports `Providers:VectorStore=Qdrant` and `Providers:Ai=Ollama`; selecting Azure providers fails explicitly until their adapters are implemented. Add the Azure adapters and registrations later without making Application or Domain depend on provider SDK types. Preserve vector payload, identifier, and retrieval contracts where supported, and explicitly map provider-specific scoring and filtering behavior.

The Azure adapters are target work, not capabilities currently implemented in this repository. Keep Azure endpoints, deployment/model identifiers, API versions, and credentials in configuration or managed identity; do not reuse local Ollama/Qdrant settings for Azure.

## 5. Azure Service Bus design

Use Azure Service Bus for **asynchronous commands and integration events**, not for request/response search endpoints.

Initial flows:

| Producer | Message | Consumer | Purpose |
|---|---|---|---|
| Drug Catalog | `DrugIngested` | Knowledge Indexing Worker | Index newly stored or updated drug label data |
| API / operations endpoint | `BuildIndexRequested` | Knowledge Indexing Worker | Start a full or scoped index build |
| Seeding workflow | `SeedingCompleted` | Analytics | Record completion and operational metrics |
| User-facing services | `SearchCompleted`, `RagAnswerCompleted` | Analytics | Populate analytics projections |

Use topics with independent subscriptions when multiple consumers need the same event; use queues for work handled by one competing-consumer group. Define entities and subscriptions through infrastructure as code.

Message handling requirements:

- Include a stable message ID, event type and schema version, UTC timestamp, and correlation/trace ID.
- Make handlers idempotent; expect at-least-once delivery.
- Use bounded retries and exponential backoff for transient failures. Dead-letter poison or invalid messages, with documented inspection and replay procedures.
- Use the transactional outbox when a database update must reliably produce an event. Do not publish an event before its corresponding database transaction is committed.
- Configure message TTL, lock renewal, concurrency, duplicate detection, and sessions only where ordering or workload requirements justify them.
- Use managed identity and least-privilege Azure RBAC. Keep secrets out of source control.

## 6. Implementation phases

### Phase 0 — Baseline and contracts

1. Document endpoint behavior, data ownership, dependencies, and current operational constraints.
2. Add correlation IDs, structured logs, health checks, and baseline latency/error metrics.
3. Define service contracts and event schemas before moving code.
4. Confirm deployment, database, and Azure Service Bus cost constraints.

**Exit criteria:** baseline tests and metrics exist; proposed boundaries and event contracts are reviewed.

### Phase 1 — Asynchronous indexing

1. Extract the existing background ingestion and vector-index build workflows into a worker process.
2. Add `BuildIndexRequested` and `DrugIngested` messages, initially using a single queue or topic/subscription as required by consumers.
3. Implement idempotency, retries, dead-letter handling, and an outbox where database updates publish events.
4. Provide a clear asynchronous job/status API for full builds. Do not add
   synchronous compatibility routes unless there is a concrete requirement.

**Exit criteria:** indexing can be monitored, retried, and replayed without duplicate or inconsistent data.

### Phase 2 — Drug Catalog and Search

1. Define ownership of drug records and OpenFDA ingestion.
2. Extract the catalog/search API and its persistence boundary.
3. Publish integration events only after successful persistence.
4. Verify Gateway routing for the configured Catalog/Semantic endpoints and
   404 responses for unsupported paths.

**Exit criteria:** Catalog owns its data access and its documented search/seed
  contract is verified.

### Phase 3 — Semantic Search and RAG

1. Extract semantic retrieval behind a stable HTTP contract.
2. Extract RAG answering separately only if its deployment/scaling needs justify the additional service boundary.
3. Preserve current similarity filtering and source attribution behavior.
4. Add timeouts, cancellation, and dependency health checks for the selected embedding and vector-search providers.

**Exit criteria:** the documented service contract and answer grounding are
  verified by integration tests.

### Phase 4 — Optional capabilities

1. Add Analytics, extra event types, or a separate RAG host only when there is a
   concrete product or operational requirement.
2. Deploy services independently only when deployment or scaling needs justify
   that operational cost.

**Exit criteria:** no extra service or capability is added without an explicit
  requirement.

## 7. Deployment and operations

- Prefer the simplest hosting option that meets the team's scaling and availability requirements; evaluate Azure Container Apps before adopting AKS unless Kubernetes capabilities are specifically needed.
- Provision Service Bus, Azure AI Search, Azure OpenAI Service, identities, network access, monitoring, and application hosting using Bicep or Terraform.
- Store secrets in Azure Key Vault; prefer managed identities for Service Bus, SQL, and other supported Azure resources.
- Use Application Insights / Azure Monitor for distributed tracing, structured logs, dependency telemetry, and alerts.
- Track request latency and errors, queue depth and age, retries and dead letters, indexing throughput/failures, and Azure AI Search/Azure OpenAI dependency health.
- Deploy services independently through CI/CD; define health probes, resource limits, rollout checks, and rollback procedures.

## 8. Testing and acceptance

- Unit-test business rules and event handlers.
- Integration-test service APIs, persistence boundaries, and Service Bus behavior.
- Test duplicate delivery, transient outages, poison messages, cancellation, and dead-letter replay.
- Add end-to-end tests for search, ingestion-to-indexing, semantic search, and RAG.
- Run all automated and integration tests locally. Use local Qdrant/Ollama for provider integration tests and local fakes/mocks for Azure adapters; tests must not require deployed Azure AI services.
- Verify documented APIs, event delivery, indexing results, and recovery
  between services in this repository before network exposure.
- Review Azure AI Search and Azure OpenAI configuration, quotas, and costs before deployment; live Azure testing is outside this plan's test scope.

## 9. Key risks and mitigations

| Risk | Mitigation |
|---|---|
| Increased operational complexity | Extract incrementally; automate deployment, observability, and local integration tests |
| Duplicate or lost work | Idempotent consumers, outbox, retries, and dead-letter monitoring |
| Inconsistent data across services | Explicit ownership, versioned events, and reconciliation |
| Search behavior changes | Test and document each service's own HTTP contract and behavior |
| Excessive cloud cost | Validate service tiers and usage assumptions before provisioning |
| Provider behavior differs between local and Azure | Keep provider adapters behind stable interfaces; test mapping, ranking, and error behavior locally |
| Azure AI services are unavailable or misconfigured | Timeouts, health checks, bounded retries, and explicit degraded behavior |

## 10. Current state and next milestone

The local indexing slice, Catalog, Semantic host, and Gateway are implemented.
Their unit/component tests do not establish live broker/provider behavior or
service-to-service interoperability. Next, verify Catalog persistence/outbox →
`DrugIngested` → worker → Qdrant, including duplicate delivery and recovery,
then exercise the full-build job API and Semantic host with configured local
providers. Azure AI adapters and Azure deployment remain later work. Do not
make the normal test suite depend on deployed Azure services.
