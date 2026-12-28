# DrugExplorer Microservices

This repository contains the independently buildable DrugExplorer services.
Service source and project dependencies are maintained here.

## Architecture documentation

- [Architecture plan](docs/microservices-architecture-plan.md)
- [Development plan by phase](docs/DEVELOPMENT-PLAN.md) — detailed task breakdown and exit criteria per phase, current implementation status.
- [Architecture diagrams](docs/microservices-architecture-diagrams.md)
- [Azure Service Bus guide](docs/microservices-azure-service-bus-guide.md)
- [Quick reference](docs/MICROSERVICES-QUICK-REFERENCE.md)
- [Локальная асинхронная индексация](docs/local-indexing.md) — устройство, настройка и проверка первого рабочего среза.

## Provider profiles

| Runtime | Embeddings and chat | Vector search and indexing |
|---|---|---|
| Local development and tests | Ollama | Qdrant |
| Azure deployment | Azure OpenAI Service | Azure AI Search |

Qdrant and Ollama are local-only. Tests run locally and must not require live Azure services. Azure adapters are planned; the documentation distinguishes this target from the current backend implementation.

## Deployment direction

The services currently build from one solution in this repository. Independent
CI/CD workflows, Azure infrastructure, and production deployments are future
work; this repository does not yet provision or deploy the services to Azure.

## Current solution

- `src/DrugExplorer.Contracts` contains versioned inter-service message contracts.
- `src/DrugExplorer.ProviderAbstractions` contains provider-neutral AI and vector-store interfaces.
- `src/DrugExplorer.Providers.Ollama` contains local Ollama embedding and chat adapters.
- `src/DrugExplorer.Providers.Qdrant` contains local Qdrant indexing and search adapters.
- `src/DrugExplorer.Providers.DependencyInjection` selects and registers the configured local providers.
- `src/DrugExplorer.Shared` owns the application logic and domain types used by the Catalog and Semantic services.
- `src/DrugExplorer.DrugCatalog.Service` exposes drug search and seeding endpoints, owns the `DrugCatalog` SQL schema, and publishes `DrugIngested` through its transactional outbox.
- `src/DrugExplorer.Semantic.Service` exposes `/api/drugs/semantic-search` and `/api/drugs/custom-question`, using repository-owned search and RAG logic through local provider adapters.
- `src/DrugExplorer.Gateway.Service` is a local YARP gateway that routes only the configured Catalog and Semantic endpoints. Unconfigured paths return 404; the Gateway does not proxy to another application.
- `src/DrugExplorer.Indexing.Service` accepts indexing jobs and publishes them via a SQL-backed outbox.
- `src/DrugExplorer.Indexing.Worker` consumes full-build requests and `DrugIngested` events from separate Azure Service Bus queues. It reads drug pages or targeted drug records from the Catalog API and indexes them with Ollama and Qdrant.
- `src/DrugExplorer.Indexing.Shared` stores job state and messaging infrastructure; `scripts/indexing-jobs.sql` creates its local SQL table.
- `src/DrugExplorer.Indexing.Core` owns the chunking/embedding pipeline independently of the Catalog/Semantic application layer; it also contains `VerificationReportBuilder`, which compares the Catalog-derived expected chunk count against Qdrant, inspects a sample of stored vectors for malformed/mis-dimensioned embeddings, and runs sample similarity queries.
- `src/DrugExplorer.Indexing.VerificationReport` is a CLI tool that builds and prints the verification report (`dotnet run --project src/DrugExplorer.Indexing.VerificationReport`, or `-- --json` for machine-readable output); it exits non-zero when the report finds a mismatch, malformed embeddings, or dimension problems.
- `src/DrugExplorer.Indexing.DeadLetterReplay` is a manual CLI for inspecting indexing dead letters and scheduling a new job for a selected failed job. It uses a SQL replay ledger and the existing outbox; see [local indexing](docs/local-indexing.md#manual-dead-letter-replay) for setup and limitations.
- The Catalog service owns its OpenFDA client and schema; the worker reads Catalog records through the protected Catalog API.
- The Catalog service's `DrugIngested` publisher is optional and requires a separately configured queue. The worker consumes events from `ServiceBus:DrugIngestedQueueName`; each event refreshes matching Catalog drug points without replacing the full-build flow through `Indexing.Service`. Events for records not yet present in Catalog can be dead-lettered. Live Service Bus delivery and failure behavior still need integration testing.
- `DrugExplorer.DrugCatalog.Service` requires `ConnectionStrings:DrugCatalog` and `DrugCatalog:InternalApiKey`; the worker uses `DrugCatalog:BaseUrl` and the same API key. The `DrugCatalog` schema is initialized by the service at startup.
- `tests/DrugExplorer.Contracts.Tests` verifies contract serialization without contacting Azure.
- `tests/DrugExplorer.Providers.Ollama.Tests` verifies the Ollama HTTP mappings with a local stub handler.
- `tests/DrugExplorer.Providers.Qdrant.Tests` verifies Qdrant index, search, and vector-health-inspection HTTP mappings with a local stub handler.
- `tests/DrugExplorer.Providers.DependencyInjection.Tests` verifies provider selection and registration.
- `tests/DrugExplorer.Indexing.Service.Tests` verifies outbox publication and retries without Azure.
- `tests/DrugExplorer.DrugCatalog.Service.Tests` verifies Catalog persistence, duplicate OpenFDA ID handling, and indexing-page reads.
- The Catalog tests also cover normalization, grouping, and OpenFDA mapping.
- `tests/DrugExplorer.Indexing.Worker.Tests` verifies message handling with local test doubles.
- `tests/DrugExplorer.Indexing.Core.Tests` verifies indexing, deduplication, failure handling, and the verification report's Catalog/Qdrant comparison.
- `tests/DrugExplorer.Semantic.Service.Tests` verifies the HTTP contracts, semantic grouping, RAG behavior, and provider integration using local HTTP stubs.
- `tests/DrugExplorer.Gateway.Service.Tests` verifies gateway routing and local CORS behavior using stub downstream services.

## Local provider configuration

The current build supports the local providers only; selecting Azure OpenAI or Azure AI Search fails explicitly until those adapters are implemented. Configure the providers in the application configuration:

```json
{
  "Providers": {
    "VectorStore": "Qdrant",
    "Ai": "Ollama"
  },
  "Qdrant": {
    "BaseUrl": "http://localhost:6333/",
    "CollectionName": "drug_chunks",
    "VectorSize": 768
  },
  "Ollama": {
    "BaseUrl": "http://localhost:11434/",
    "EmbeddingModel": "nomic-embed-text",
    "ChatModel": "llama3.2"
  }
}
```

Set the Ollama model names to models available in the local Ollama installation.

The worker registers the providers in its composition root:

```csharp
builder.Services.AddDrugExplorerProviders(builder.Configuration);
```

To start the semantic service locally with Qdrant and Ollama configured:

```powershell
dotnet run --project .\src\DrugExplorer.Semantic.Service --urls http://localhost:5060
```

For local gateway testing, start Catalog on port 5050 and the semantic service
on 5060, then run:

```powershell
dotnet run --no-restore --project .\src\DrugExplorer.Gateway.Service --urls http://localhost:5070
```

The gateway sends search and seed requests to Catalog and semantic-search and
custom-question requests to the semantic service. Only these configured
endpoints are routed; `/api/drugs/build-vector-index`, `/indexing/jobs`, and
other unconfigured paths return 404. Destination URLs are configured in the
gateway's `ReverseProxy:Clusters` settings. `/health` checks only the gateway
process, not its downstreams.

This is for local testing, not production exposure. YARP's default 100-second
activity timeout can interrupt long-running synchronous requests. Do not expose
the gateway to the network without appropriate security and operational
controls. The semantic endpoints have not yet been verified against live
providers.

For the API/worker setup, Azure queue prerequisites, state handling and limitations,
see [local indexing](docs/local-indexing.md). Azure AI adapters remain future work.
Run the full local test suite from the repository root:

```powershell
dotnet restore .\DrugExplorer.Microservices.sln --source https://api.nuget.org/v3/index.json
dotnet test .\DrugExplorer.Microservices.sln --no-restore
```
