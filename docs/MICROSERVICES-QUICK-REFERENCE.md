# DrugExplorer Microservices Migration — Quick Reference

## Related documents

- [Migration plan](microservices-architecture-plan.md) — proposed boundaries, Azure Service Bus design, phased extraction, and acceptance criteria.
- [Architecture diagrams](microservices-architecture-diagrams.md) — system overview, data ownership, event flows, and deployment view.
- [Azure Service Bus guide](microservices-azure-service-bus-guide.md) — illustrative publisher, consumer, configuration, and CLI examples.
- [Local indexing](local-indexing.md) — current API/worker implementation and local runbook.

## Suggested service boundaries

These are architectural boundaries, not a claim that each item runs as a
separate deployed service today. The current Catalog and Semantic HTTP hosts,
Indexing API/Worker, and local Gateway are listed below.

1. **API Gateway** — preserve the existing public API and route requests.
2. **Drug Catalog and Search** — own drug records and OpenFDA ingestion.
3. **Knowledge Indexing Worker** — process indexing and seeding work asynchronously.
4. **Semantic Search** — embed queries and retrieve matching chunks through the configured vector-store adapter.
5. **RAG Answering** — retrieve context, generate answers, and return source attribution.
6. **Analytics** — build read models from integration events.

Extract services incrementally. Avoid shared table access and do not split components without a clear ownership or scaling need.

## AI and vector providers

| Runtime | Embedding/chat provider | Vector provider |
|---|---|---|
| Local development and tests | Ollama | Qdrant |
| Azure deployment | Azure OpenAI Service | Azure AI Search |

Keep both provider sets behind application interfaces. Qdrant and Ollama are local-only; do not deploy them to Azure. Keep tests local and do not require live Azure services.

## Current implementation status

- Implemented: versioned `BuildIndexRequested` and `DrugIngested` contracts; provider abstractions; Ollama embedding/chat adapters; Qdrant index writing, counting, and search.
- Implemented: configuration-based DI selection through `Providers:VectorStore` and `Providers:Ai`, currently supporting only `Qdrant` and `Ollama`.
- Implemented: `DrugExplorer.DrugCatalog.Service` exposes `/api/drugs/search` and `/api/drugs/seed-medicaments`, owns a dedicated `DrugCatalog` SQL schema, and writes versioned `DrugIngested` events to its transactional outbox.
- Implemented: local indexing API and worker, SQL-backed job/outbox state, and an Azure Service Bus queue sender/consumer. The worker now reads drug pages from the Catalog service rather than the monolith's database.
- Implemented: the Semantic host serves semantic search and RAG together; it is not split into separate deployments.
- Implemented: a read-only verification report (`DrugExplorer.Indexing.VerificationReport` CLI, backed by `VerificationReportBuilder`) comparing Catalog-derived chunk counts to Qdrant, sampling vectors for malformed/mis-dimensioned embeddings, and running sample similarity queries.
- Implemented: a manual CLI for inspecting and replaying selected failed full-build dead letters. `DrugIngested` event dead letters do not have a replay workflow.
- Transitional: Catalog and indexing services reuse tested search, seeding, OpenFDA, and domain code from the existing backend. Existing monolith routes/data remain available until traffic cutover; run `scripts/migrate-drugs-to-catalog.sql` to backfill the Catalog schema.
- Implemented locally: a YARP gateway routes Catalog and semantic endpoints to
  their services and other drug routes to the monolith. Cutover and rollback
  have not been verified.
- Not implemented yet: Azure AI Search/Azure OpenAI adapters, an Analytics host,
  and automated Azure provisioning.
- The full solution can be tested locally with `dotnet test .\DrugExplorer.Microservices.sln --no-restore`.

## Azure Service Bus

- Use queues for competing workers and topics with subscriptions when several consumers need the same event.
- Keep user-facing search and RAG request/response flows synchronous over HTTP.
- Implemented: the `index-builds` queue carries `BuildIndexRequested`; the
  separate `drug-ingested` queue carries `DrugIngested`.
- Proposed only: analytics events such as `SearchCompleted` and
  `RagAnswerCompleted`; they are not published by the current services.
- Include stable message IDs, event type/schema version, UTC timestamp, and correlation ID.
- Make consumers idempotent; use bounded retries, exponential backoff, dead-letter monitoring, and an outbox for reliable event publication.
- Prefer managed identity and least-privilege RBAC; do not commit connection strings or secrets.

## Migration milestones

| Milestone | Main outcome |
|---|---|
| Baseline and contracts | Document existing behavior, ownership, telemetry, and event schemas |
| Async indexing | Move indexing to a worker and verify retries, idempotency, and dead-letter handling |
| Drug Catalog and Search | Extract persistence ownership while preserving HTTP behavior |
| Semantic Search and RAG | Extract only where independent deployment or scaling is justified |
| Analytics and retirement | Build event-fed projections, shift traffic gradually, and retire old paths safely |

## Operational checklist

- [ ] Define service and data ownership.
- [ ] Keep API and event contracts versioned.
- [ ] Provision Azure resources with Bicep or Terraform.
- [ ] Configure managed identities, network restrictions, and secret storage.
- [ ] Monitor latency, errors, queue age, retries, dead letters, and indexing outcomes.
- [ ] Test duplicate delivery, dependency outages, poison messages, replay, and rollback.
- [ ] Confirm Azure quotas and costs before deploying production workloads.

## Next milestone

The local Gateway routing is implemented and tested with stubs; it does not
provide shadow traffic. Next, compare Catalog and Semantic responses/side
effects with the monolith, reconcile Catalog data safely, and verify live
Catalog → outbox → `DrugIngested` → worker → Qdrant delivery and recovery before
any client cutover or legacy-write retirement. Follow
[DEVELOPMENT-PLAN.md](DEVELOPMENT-PLAN.md) for the current phase and exit
criteria.
