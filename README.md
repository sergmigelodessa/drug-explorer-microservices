# DrugExplorer Microservices

This repository contains the incremental microservices implementation for DrugExplorer. The existing backend remains a separate project and is not part of this repository.

## Architecture documentation

- [Migration plan](docs/microservices-architecture-plan.md)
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

## GitHub Actions and deployments

Keep the services in this repository initially, with independent CI/CD workflows per service. Azure infrastructure and shared platform resources should be defined as code alongside the service deployment configuration.

## Current solution

- `src/DrugExplorer.Contracts` contains versioned inter-service message contracts.
- `src/DrugExplorer.ProviderAbstractions` contains provider-neutral AI and vector-store interfaces.
- `src/DrugExplorer.Providers.Ollama` contains local Ollama embedding and chat adapters.
- `src/DrugExplorer.Providers.Qdrant` contains local Qdrant indexing and search adapters.
- `src/DrugExplorer.Providers.DependencyInjection` selects and registers the configured local providers.
- `src/DrugExplorer.Indexing.Api` accepts indexing jobs and publishes them via a SQL-backed outbox.
- `src/DrugExplorer.Indexing.Worker` consumes Azure Service Bus jobs and indexes local SQL data with Ollama and Qdrant.
- `src/DrugExplorer.Indexing.Shared` stores job state and messaging infrastructure; `scripts/indexing-jobs.sql` creates its local SQL table.
- `src/DrugExplorer.Indexing.Core` owns the chunking/embedding pipeline independently of the monolith (no reference to `DrugExplorer.Application`/`Domain`); it also contains `VerificationReportBuilder`, which compares the SQL-derived expected chunk count against Qdrant, inspects a sample of stored vectors for malformed/mis-dimensioned embeddings, and runs sample similarity queries.
- `src/DrugExplorer.Indexing.VerificationReport` is a CLI tool that builds and prints the verification report (`dotnet run --project src/DrugExplorer.Indexing.VerificationReport`, or `-- --json` for machine-readable output); it exits non-zero when the report finds a mismatch, malformed embeddings, or dimension problems.
- The indexing worker still references the sibling `DrugExplorer.Persistence` project to read the shared `Drugs` table; this is a transitional dependency until Drug Catalog ownership moves out in Phase 2.
- The `DrugIngested` contract is published by the monolith (not by this repository): `DrugExplorer.Persistence`'s `MedicamentRepo` writes a transactional outbox row when a drug is inserted (OpenFDA seeding), and `DrugExplorer.Infrastructure.Messaging.DrugIngestedOutboxPublisher` drains it into Service Bus when `ServiceBus:ConnectionString`/`ServiceBus:DrugIngestedQueueName` are configured. No service in either repository consumes it yet.
- `tests/DrugExplorer.Contracts.Tests` verifies contract serialization without contacting Azure.
- `tests/DrugExplorer.Providers.Ollama.Tests` verifies the Ollama HTTP mappings with a local stub handler.
- `tests/DrugExplorer.Providers.Qdrant.Tests` verifies Qdrant index, search, and vector-health-inspection HTTP mappings with a local stub handler.
- `tests/DrugExplorer.Providers.DependencyInjection.Tests` verifies provider selection and registration.
- `tests/DrugExplorer.Indexing.Api.Tests` verifies outbox publication and retries without Azure.
- `tests/DrugExplorer.Indexing.Worker.Tests` verifies message handling with local test doubles.
- `tests/DrugExplorer.Indexing.Core.Tests` verifies indexing, deduplication, failure handling, and the verification report's SQL/Qdrant comparison.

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

For the API/worker setup, Azure queue prerequisites, state handling and limitations,
see [local indexing](docs/local-indexing.md). Azure AI adapters remain future work.
Run the full local test suite from the repository root:

```powershell
dotnet restore .\DrugExplorer.Microservices.sln --source https://api.nuget.org/v3/index.json
dotnet test .\DrugExplorer.Microservices.sln --no-restore
```
