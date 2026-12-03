# План разработки микросервисов DrugExplorer

Этот документ детализирует фазы миграции из [microservices-architecture-plan.md](microservices-architecture-plan.md)
по текущему состоянию кода в `src/` и `tests/`, а также по рантайм-деталям из
[local-indexing.md](local-indexing.md). Он не заменяет план миграции, а конкретизирует
его до уровня задач и критериев готовности. Обновляйте этот документ по мере выполнения
задач и изменения границ сервисов.

## Как читать этот план

- Статусы: ✅ сделано, 🟡 частично сделано, ❌ не начато.
- Каждая фаза содержит: что уже есть, что осталось, конкретные задачи, exit criteria.
- Целевая архитектура (6 сервисов) и провайдер-профили (локально Ollama/Qdrant, в Azure
  Azure OpenAI/Azure AI Search) не меняются — см. [microservices-architecture-plan.md](microservices-architecture-plan.md#2-target-architecture).

---

## Сводная таблица фаз

| Фаза | Название | Статус | Ключевой результат |
|---|---|---|---|
| 0 | Baseline и контракты | 🟡 частично | Контракты событий и метрики существуют частично |
| 1 | Асинхронная индексация | 🟡 частично | API + Worker работают локально через Service Bus, но ещё зависят от монолита |
| 2 | Drug Catalog and Search | ❌ не начато | Выделение каталога/поиска с собственным хранилищем |
| 3 | Semantic Search и RAG | ❌ не начато | Выделение семантического поиска и RAG как отдельных сервисов |
| 4 | Analytics и ретирмент | ❌ не начато | Проекции из событий, отключение старых путей монолита |

---

## Фаза 0 — Baseline и контракты

### Что уже есть
- ✅ Документация текущего поведения backend: [doc-backend.md](../../DrugExplorer/doc-backend.md)
  описывает эндпоинты, потоки данных, конфигурацию, troubleshooting.
- ✅ Версионированные контракты сообщений: `BuildIndexRequested`, `DrugIngested`
  в `src/DrugExplorer.Contracts`, покрыты тестами сериализации
  (`tests/DrugExplorer.Contracts.Tests`).
- ✅ Провайдер-нейтральные интерфейсы (`IEmbeddingService`, `IChatCompletionService`,
  `IVectorStore`, `IVectorIndexWriter`) в `src/DrugExplorer.ProviderAbstractions`.

### Что осталось
- ❌ Корреляционные ID, структурированные логи и health checks для `Indexing.Api` /
  `Indexing.Worker` отдельно от монолита (сейчас есть только базовое логирование).
- ❌ Базовые метрики латентности/ошибок (baseline) для сравнения до/после миграции
  каждого сервиса.
- ❌ Подтверждённые ограничения по стоимости/региону Azure Service Bus, Azure AI Search,
  Azure OpenAI — пока только рекомендации в `local-indexing.md` ("создайте вручную в
  Azure Portal, предварительно согласовав подписку/тариф").

### Задачи
1. Добавить correlation ID (например, через `DrugExplorer.Indexing.Shared`) и прокидывать
   его через `IndexingJobs` → Service Bus message → логи worker.
2. Добавить `/health` эндпоинт в `Indexing.Api` (проверка SQL) и в `Indexing.Worker`
   (проверка Service Bus/Qdrant/Ollama).
3. Зафиксировать baseline-метрики текущего монолитного `/build-vector-index` (время,
   ChunksFailed) для последующего сравнения с worker-реализацией.

### Exit criteria
- Контракты событий согласованы и покрыты тестами (✅ уже выполнено для `Contracts`).
- Есть baseline по латентности и ошибкам хотя бы для индексации.

---

## Фаза 1 — Асинхронная индексация (текущий фокус)

Это единственная фаза, где уже есть работающий код. Ниже — детальный разбор по
подпунктам плана миграции (раздел 6, Phase 1) и по факту из `local-indexing.md`.

### Что уже сделано

| Подпункт плана | Статус | Детали |
|---|---|---|
| Извлечь ingestion/build-index в worker | ✅ | `src/DrugExplorer.Indexing.Worker` читает `Drugs`, эмбеддит через Ollama, пишет в Qdrant |
| Сообщения `BuildIndexRequested`, `DrugIngested` | ✅ | `BuildIndexRequested` используется в потоке API→Worker; `DrugIngested` публикуется монолитом через транзакционный outbox (`MedicamentRepo` → `DrugIngestedOutboxMessages` → `DrugIngestedOutboxPublisher`) при вставке препаратов (OpenFDA seeding, Процесс 1); пока без потребителя |
| Идемпотентность | ✅ | Детерминированные Point ID в Qdrant + SQL application lock (`sp_getapplock`) сериализует построения одного job |
| Retry с backoff | ✅ | Worker помечает job `RetryPending`, повторяет с увеличивающейся задержкой |
| Dead-letter handling | ✅ | На 5-й доставке — `Failed` + сообщение уходит в DLQ; некорректные сообщения — сразу в DLQ |
| Outbox для публикации событий | ✅ | `Indexing.Api` пишет job в SQL, фоновый издатель читает неотправленные и публикует в Service Bus, затем помечает `publishedAtUtc` |
| HTTP-совместимость со старым эндпоинтом | ✅ | Старый `/api/drugs/build-vector-index` в монолите остаётся без изменений, новый API добавляет `POST /indexing/jobs` + `GET /indexing/jobs/{jobId}` |

### Что осталось (конкретные пробелы)

1. **Временная зависимость от монолита** — `Indexing.Worker` подключает `Persistence`
   монолита (а через него транзитивно `Application`/`Domain`) как project reference и
   читает его же базу (`doc-backend.md`, `README.md: "transitional dependency"`). Статус:
   - ✅ Логика чанкинга (`DrugChunks.BuildPointId`, извлечение секций лейбла,
     `DrugChunkType`) вынесена в `DrugExplorer.Indexing.Core` как самостоятельная
     копия без ссылки на монолит (`IDrugRecordRepository`/`DrugRecord` заменили
     `IMedicamentRepository`/`Drug` из `Application`/`Domain`); `Indexing.Core.csproj`
     больше не ссылается на `DrugExplorer.Application`.
   - ❌ Собственная точка владения данными `Drugs` для worker ещё не определена —
     `DrugRecordRepository` в `Indexing.Worker` по-прежнему читает `DrugExplorerDbContext`
     монолита напрямую (через `Persistence`); это осознанно отложено до появления
     Drug Catalog API в Фазе 2.
2. **`DrugIngested` публикуется без потребителя** — закрыто для продюсера: монолитный
   `MedicamentRepo.InsertAsync`/`AddRangeAsync` (вызывается из `MedicamentSeedService`,
   т.е. из Процесса 1 "OpenFDA → SQL", а не из `DrugKnowledgeIngestionService` — это
   отдельный legacy-механизм ingestion во время поиска) в той же `SaveChangesAsync`
   пишет строку в `DrugIngestedOutboxMessages`; фоновый `DrugIngestedOutboxPublisher`
   (`DrugExplorer.Infrastructure.Messaging`) публикует `DrugIngested` в Service Bus и
   помечает строку опубликованной. Публикация включается только если заданы
   `ServiceBus:ConnectionString`/`ServiceBus:DrugIngestedQueueName`; без них события
   просто копятся в outbox. Осталось: ни один сервис пока не потребляет `DrugIngested`
   (естественный потребитель — Процесс 2/Indexing.Worker, чтобы переходить на
   событийный, а не только ручной/HTTP-триггер переиндексации — see Фаза 2).
3. **Нет verification-отчёта** (пункт из `qdrant-migration.md`, чекбокс не закрыт):
   сверка количества SQL vs Qdrant, некорректные embeddings, пример similarity-запросов.
   — ✅ закрыто: `VerificationReportBuilder` (`DrugExplorer.Indexing.Core`) сравнивает
   ожидаемое количество чанков из SQL с количеством точек в Qdrant (`IVectorStore.CountAsync`),
   выборочно проверяет векторы через `IVectorIndexInspector`/`QdrantVectorIndexInspector`
   (malformed embeddings, несовпадение размерности) и прогоняет несколько эталонных
   similarity-запросов; `DrugExplorer.Indexing.VerificationReport` — CLI, печатающий
   отчёт (текст или `--json`) и возвращающий ненулевой код выхода при расхождении.
4. **Нет автоматического replay DLQ** — после устранения причины сбоя сейчас нужно
   вручную создавать новый job; нужен хотя бы один эндпоинт/скрипт повторного запуска.
5. **Нет аутентификации** на `Indexing.Api` — по дизайну "только localhost", но перед
   любым сетевым доступом (даже внутри VPN) это нужно закрыть.
6. **Service Bus connection string, а не managed identity** — `local-indexing.md`
   явно фиксирует это как текущее ограничение.
7. **Нет integration-тестов** на дубликаты доставки, временные сбои Service Bus/SQL,
   poison-сообщения, cancellation — план (раздел 8) требует их, в `tests/` пока есть
   только unit/компонентные тесты с локальными даблами.
8. **Нет мониторинга** queue depth/age, retries, dead letters — нет интеграции с
   Application Insights/Azure Monitor.

### Задачи Фазы 1 (в порядке приоритета)

1. ✅ Выделить чанкинг/эмбеддинг-пайплайн из монолита в `Indexing.Core` без ссылок на
   `DrugExplorer.Application`/`Domain` — закрыто: `Indexing.Core` содержит собственные
   `DrugRecord`, `DrugChunkType`, `DrugChunks`, `IDrugRecordRepository`; реализация
   репозитория (`DrugRecordRepository`, читающий `DrugExplorerDbContext` монолита)
   осталась в `Indexing.Worker` как явная транзитная зависимость до Фазы 2.
2. ✅ Добавить публикацию `DrugIngested` при создании/обновлении препарата — закрыто:
   `MedicamentRepo` (монолит) пишет outbox-строку в той же транзакции, что и вставку
   `Drug`; `DrugIngestedOutboxPublisher` (монолит, `Infrastructure.Messaging`) публикует
   событие в Service Bus, когда он сконфигурирован. Осталось на будущее (не блокирует
   закрытие этой задачи): ни один сервис ещё не потребляет `DrugIngested` — это станет
   актуальным, когда Indexing.Worker сможет переходить на событийный триггер вместо
   только ручного/HTTP запуска, и/или при выделении Drug Catalog в Фазе 2.
3. ✅ Реализовать verification-отчёт (SQL count vs Qdrant count, sample similarity) как
   отдельный эндпоинт или CLI-скрипт — закрыто как CLI-инструмент
   (`DrugExplorer.Indexing.VerificationReport`), чтобы не добавлять незащищённый HTTP-
   эндпоинт на `Indexing.Api` (см. пункт 5 ниже про отсутствие аутентификации) и не
   добавлять туда транзитную зависимость от монолита только ради диагностики.
4. Добавить DLQ replay (вручную запускаемый, не обязательно автоматический).
5. Добавить health checks и структурированное логирование с correlation ID.
6. Написать integration-тесты: дублирование сообщений, недоступность SQL/Service Bus
   во время обработки, повреждённое сообщение → DLQ, отмена длительного job.
7. Перевести Service Bus auth на managed identity (актуально только при реальном
   Azure-деплое, для чистого local-only контура можно отложить).

### Exit criteria (из плана, конкретизировано)

- [x] Индексация выполняется в отдельном процессе (worker), не блокируя API.
- [x] Повторная обработка одного и того же job не создаёт дублирующих точек в Qdrant.
- [ ] Worker не содержит project reference на монолит.
- [ ] `DrugIngested` публикуется и имеет хотя бы одного потребителя.
- [x] Есть verification-отчёт согласования SQL/Qdrant.
- [ ] Есть integration-тесты на retry/DLQ/cancellation.
- [ ] Есть health checks и базовые метрики очереди.

---

## Фаза 2 — Drug Catalog and Search

### Цель
Выделить каталог препаратов и OpenFDA ingestion в отдельный сервис с собственным
хранилищем, сохранив HTTP-контракт `/search` без изменений для клиентов.

### Предпосылки из Фазы 1
- Чанкинг/ingestion-логика уже не должна жить только в монолите (см. задачу 1 Фазы 1).
- `DrugIngested` уже должен публиковаться хотя бы одним продюсером.

### Задачи
1. Определить владение данными: `Drugs` переходит под сервис Catalog; монолит и
   Indexing Worker перестают читать таблицу напрямую и используют API/события.
2. Вынести `IDrugSearchService`, `IMedicamentSeedService`, OpenFDA-клиент и кэш поиска
   в новый сервис (`DrugCatalog.Api` или аналогичное имя).
3. Публиковать `DrugIngested` только после успешного коммита в БД каталога (outbox,
   как уже реализовано в `Indexing.Api` — переиспользовать паттерн).
4. Завести отдельную БД (или как минимум отдельную схему) для каталога, если общая
   SQL Server база пока остаётся общей инфраструктурой.
5. Прогнать существующий набор запросов через Gateway (как только он появится) и
   сравнить ответы с монолитом (shadow-сравнение).

### Exit criteria
- Поведение `/search` идентично монолиту по контракту ответа.
- Сервис владеет своим хранилищем; никто больше не пишет в таблицу `Drugs` напрямую.
- `DrugIngested` публикуется каталогом, а не монолитом.

---

## Фаза 3 — Semantic Search и RAG

### Цель
Вынести эмбеддинг запроса + векторный ретрив (Semantic Search) и, при наличии
отдельной потребности в масштабировании, — генерацию ответа (RAG Answering).
Обе части остаются синхронными HTTP-сервисами (не через Service Bus), так как
клиенту нужен немедленный ответ.

### Задачи
1. Вынести `ISemanticSearchService` в отдельный сервис со стабильным HTTP-контрактом;
   сохранить группировку по `DrugKey` и логику "лучший чанк на препарат".
2. Решить, нужен ли RAG как отдельный сервис, или его можно оставить вызывающим
   Semantic Search по HTTP из того же процесса, что и каталог/gateway — критерий:
   независимые требования к масштабированию/деплою.
3. Сохранить порог `similarity >= 0.35` и fallback-поведение RAG при отсутствии
   контекста (не галлюцинировать).
4. Добавить таймауты, cancellation и health checks зависимостей (Qdrant/Ollama,
   позже Azure AI Search/Azure OpenAI).
5. Добавить Azure-адаптеры для `IVectorStore`/`IEmbeddingService`/`IChatCompletionService`
   только на этом этапе или позже — согласно плану, это отдельная задача, не блокирующая
   локальную работу сервисов.

### Exit criteria
- API-совместимость и grounding-поведение подтверждены интеграционными тестами.
- Semantic Search и RAG не зависят от внутренних деталей каталога (только через API).

---

## Фаза 4 — Analytics и ретирмент монолита

### Цель
Построить read-модели аналитики из событий (`SearchCompleted`, `RagAnswerCompleted`,
`SeedingCompleted`), затем постепенно отключить соответствующие пути в монолите.

### Задачи
1. Добавить публикацию `SearchCompleted`/`RagAnswerCompleted` из новых сервисов
   (Catalog/Semantic Search/RAG) через топик с подпиской Analytics.
2. Реализовать Analytics-сервис, строящий проекции из этих событий, без синхронной
   зависимости от user-facing запросов.
3. Сверить проекции аналитики с текущим `/analytics` эндпоинтом монолита.
4. Постепенно переключать трафик (feature flag / частичный rollout), следя за
   ошибками и латентностью; держать путь отката.
5. Удалить устаревшие пути монолита только после сверки данных и трафика.

### Exit criteria
- Каждый выделенный сервис независимо деплоится и наблюдаем (метрики/логи/трейсинг).
- Старые пути монолита отключены без потери данных или функциональности.

---

## Сквозная инфраструктура (нужна к Фазе 2–4, не блокирует Фазу 1)

- Azure AI Search / Azure OpenAI адаптеры за существующими интерфейсами.
- Azure Key Vault + managed identity вместо connection strings.
- Application Insights / Azure Monitor: трейсинг, dependency telemetry, алерты.
- Bicep/Terraform для Service Bus, SQL, AI Search, OpenAI, identities, сети.
- CI/CD per service: health probes, resource limits, rollout/rollback.

## Ссылки
- [Migration plan](microservices-architecture-plan.md) — исходный план, из которого выведены фазы.
- [Architecture diagrams](microservices-architecture-diagrams.md) — целевые и текущие диаграммы.
- [Local indexing](local-indexing.md) — фактическая реализация и ограничения Фазы 1.
- [Azure Service Bus guide](microservices-azure-service-bus-guide.md) — примеры publisher/consumer.
- [Quick reference](MICROSERVICES-QUICK-REFERENCE.md) — краткая сводка для быстрого обзора.
