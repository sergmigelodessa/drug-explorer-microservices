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

## 3. Local test topology

```text
Drug Catalog API / Indexing API / worker processes
├── SQL Server (DrugCatalog schema + indexing job state)
├── Ollama
│   ├── Embedding model
│   └── Chat model
└── Qdrant
    └── drug_chunks collection

Automated and integration tests run locally.
No live Azure AI Search or Azure OpenAI dependency is required by the test suite.
```

## 4. Azure deployment topology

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

## 5. Migration sequence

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

The first local indexing API/worker and its Azure Service Bus queue integration are implemented; the other services and Azure AI adapters shown above remain planned. See [local indexing](local-indexing.md) for the actual runtime and limitations. Test suites remain local and should use local dependencies or test doubles rather than deployed Azure services.
