using Azure.Messaging.ServiceBus;
using DrugExplorer.Indexing.Core;
using DrugExplorer.Indexing.Shared;
using DrugExplorer.Indexing.Worker;
using DrugExplorer.Providers.DependencyInjection;

var builder = Host.CreateApplicationBuilder(args);
var sql = builder.Configuration.GetConnectionString("Indexing")
    ?? throw new InvalidOperationException("ConnectionStrings:Indexing is required.");
var bus = builder.Configuration["ServiceBus:ConnectionString"]
    ?? throw new InvalidOperationException("ServiceBus:ConnectionString is required.");
var queue = builder.Configuration["ServiceBus:QueueName"]
    ?? throw new InvalidOperationException("ServiceBus:QueueName is required.");
var drugIngestedQueue = builder.Configuration["ServiceBus:DrugIngestedQueueName"]
    ?? throw new InvalidOperationException("ServiceBus:DrugIngestedQueueName is required.");
if (string.IsNullOrWhiteSpace(sql) || string.IsNullOrWhiteSpace(bus) ||
    string.IsNullOrWhiteSpace(queue) || string.IsNullOrWhiteSpace(drugIngestedQueue))
    throw new InvalidOperationException("SQL connection, Service Bus connection and queue names must not be empty.");
if (string.Equals(queue, drugIngestedQueue, StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Indexing and DrugIngested queues must be different.");

builder.Services.AddSingleton(new IndexJobStore(sql));
builder.Services.AddSingleton<IIndexJobStore>(sp => sp.GetRequiredService<IndexJobStore>());
builder.Services.AddSingleton<IIndexingLock, SqlIndexingLock>();
builder.Services.AddSingleton(new ServiceBusClient(bus));
builder.Services.AddKeyedSingleton<ServiceBusProcessor>("Indexing", (sp, _) => CreateProcessor(sp, queue));
builder.Services.AddKeyedSingleton<ServiceBusProcessor>("DrugIngested", (sp, _) => CreateProcessor(sp, drugIngestedQueue));
builder.Services.AddDrugCatalogRecordRepository(builder.Configuration);
builder.Services.AddScoped<IIndexBuilder, IndexBuilder>();
builder.Services.AddDrugExplorerProviders(builder.Configuration);
builder.Services.AddHostedService<IndexingWorker>();
builder.Services.AddHostedService<DrugIngestedWorker>();

var host = builder.Build();
await host.Services.GetRequiredService<IndexJobStore>().EnsureSchemaAsync(CancellationToken.None);
await host.RunAsync();

static ServiceBusProcessor CreateProcessor(IServiceProvider services, string queueName) =>
    services.GetRequiredService<ServiceBusClient>().CreateProcessor(queueName,
        new ServiceBusProcessorOptions
        {
            AutoCompleteMessages = false,
            MaxConcurrentCalls = 1,
            MaxAutoLockRenewalDuration = TimeSpan.FromHours(24)
        });
