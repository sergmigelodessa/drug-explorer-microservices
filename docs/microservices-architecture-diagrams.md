# DrugExplorer Microservices Architecture Diagrams

## 1. Runtime provider profiles

```mermaid
flowchart LR
    App[Application services]
    Embed[IEmbeddingService]
    Chat[IChatCompletionService]
    Vector[IVectorStore / IVectorIndexWriter]
    App --> Embed
    App --> Chat
    App --> Vector

    subgraph Local["Local development and tests"]
        Ollama[Ollama]
        Qdrant[Qdrant]
    end
    Embed --> Ollama
    Chat --> Ollama
    Vector --> Qdrant

    subgraph Azure["Azure runtime"]
        OpenAI[Azure OpenAI Service]
        Search[Azure AI Search]
    end
    Embed -. Azure adapter .-> OpenAI
    Chat -. Azure adapter .-> OpenAI
    Vector -. Azure adapter .-> Search
```

Qdrant and Ollama are local-only providers. Azure deployments will use Azure AI Search and Azure OpenAI Service. The current repository's dependency-injection registration selects Qdrant and Ollama from configuration; Azure provider adapters and registrations are planned. Application interfaces remain provider-neutral.

## 2. Target service and messaging view

```mermaid
flowchart LR
    Client[Client applications] --> Gateway[API Gateway]
    Gateway --> Catalog[Drug Catalog and Search]
    Gateway --> Semantic[Semantic Search]
    Gateway --> Rag[RAG Answering]
    Catalog -->|DrugIngested| Bus[Azure Service Bus]
    Gateway -->|BuildIndexRequested| Bus
    Bus --> Worker[Knowledge Indexing Worker]
    Catalog --> SQL[(SQL Server: DrugCatalog schema + indexing job state)]
    Worker --> SQL
    Worker --> Search[(Azure AI Search)]
    Worker -. paged internal HTTP API .-> Catalog
    Semantic --> Search
    Rag --> Search
    Semantic --> OpenAI[Azure OpenAI Service]
    Rag --> OpenAI
    Catalog -->|SearchCompleted| Bus
    Rag -->|RagAnswerCompleted| Bus
    Bus --> Analytics[Analytics]
```

Search and RAG remain synchronous HTTP requests where callers need immediate responses. Service Bus carries asynchronous indexing commands and events for downstream consumers such as Analytics.

This diagram is the proposed target, not the current runtime: semantic search
and RAG currently share one Semantic host, and Analytics events/service are not
implemented. The current Gateway routes to that single host and falls back to
the monolith for other drug routes; see the local topology below.

## 3. Current local implementation topology

```text
Client -> Gateway (port 5070)
├── /api/drugs/search, /api/drugs/seed-medicaments -> Catalog (port 5050)
├── /api/drugs/semantic-search, /api/drugs/custom-question -> Semantic (port 5060)
└── other /api/drugs/* -> legacy monolith (port 5034)

Catalog -> SQL Server (DrugCatalog schema) -> optional outbox -> Service Bus: drug-ingested
Indexing API (port 5040) -> SQL Server (indexing job state/outbox) -> Service Bus: index-builds
Service Bus -> Indexing Worker -> protected Catalog HTTP API
                         ├── Ollama (embeddings)
                         └── Qdrant (drug_chunks collection)
Semantic -> Ollama and Qdrant
```

The two queues carry different contracts and are consumed separately. The
Gateway is a local proxy with a monolith fallback, not a traffic-cutover
mechanism or shadow-traffic setup. Automated tests use stubs and do not prove
live Service Bus, SQL, Ollama, or Qdrant integration.

## 4. Local runtime dependencies

```text
Drug Catalog API / Indexing API / worker processes
├── SQL Server (DrugCatalog schema + indexing job state)
├── Ollama
│   ├── Embedding model
│   └── Chat model
└── Qdrant
    └── drug_chunks collection
```

This shows local service dependencies, not what each automated test starts.
Tests primarily use unit fakes and HTTP stubs; live SQL, Service Bus, Ollama,
and Qdrant integration checks are separate. No live Azure AI Search or Azure
OpenAI dependency is required by the test suite.

## 5. Proposed Azure deployment topology

```text
Azure
├── API Gateway and extracted services / workers
├── Azure Service Bus
├── Azure SQL Database
├── Azure AI Search
├── Azure OpenAI Service
├── Azure Key Vault / managed identities
└── Azure Monitor / Application Insights

Qdrant and Ollama are not deployed to Azure.
```

## 6. Migration sequence

```text
Current layered backend
        |
        v
Define provider-neutral interfaces and preserve API contracts
        |
        v
Extract Drug Catalog/Search with its own SQL schema
        |
        v
Extract indexing worker; read the Catalog API and use Qdrant/Ollama locally
        |
        v
Run and verify the required services locally
        |
        v
Extract catalog/search, semantic search, and RAG as justified
        |
        v
Later: implement Azure AI adapters and deploy to Azure
```

Catalog, Indexing API/Worker, Semantic host, local Gateway, and local
Ollama/Qdrant adapters are implemented. The Azure topology above is a target,
not a description of deployed infrastructure. Azure AI adapters, provisioning,
live integration verification, and safe traffic cutover remain outstanding.
See [local indexing](local-indexing.md) for runtime setup and limitations.
