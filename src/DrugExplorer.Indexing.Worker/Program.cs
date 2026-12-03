using Azure.Messaging.ServiceBus;
using DrugExplorer.Application.Interfaces;
using DrugExplorer.Indexing.Core;
using DrugExplorer.Indexing.Shared;
using DrugExplorer.Indexing.Worker;
using DrugExplorer.Persistence;
using DrugExplorer.Persistence.Repositories;
using DrugExplorer.Providers.DependencyInjection;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);
var sql = builder.Configuration.GetConnectionString("Indexing")
    ?? throw new InvalidOperationException("ConnectionStrings:Indexing is required.");
var bus = builder.Configuration["ServiceBus:ConnectionString"]
    ?? throw new InvalidOperationException("ServiceBus:ConnectionString is required.");
var queue = builder.Configuration["ServiceBus:QueueName"]
    ?? throw new InvalidOperationException("ServiceBus:QueueName is required.");
if (string.IsNullOrWhiteSpace(sql) || string.IsNullOrWhiteSpace(bus) || string.IsNullOrWhiteSpace(queue))
    throw new InvalidOperationException("SQL connection, Service Bus connection and queue name must not be empty.");

builder.Services.AddSingleton(new IndexJobStore(sql));
builder.Services.AddSingleton<IIndexJobStore>(sp => sp.GetRequiredService<IndexJobStore>());
builder.Services.AddSingleton<IIndexingLock, SqlIndexingLock>();
builder.Services.AddSingleton(new ServiceBusClient(bus));
builder.Services.AddSingleton(sp => sp.GetRequiredService<ServiceBusClient>().CreateProcessor(queue,
    new ServiceBusProcessorOptions
    {
        AutoCompleteMessages = false,
        MaxConcurrentCalls = 1,
        MaxAutoLockRenewalDuration = TimeSpan.FromHours(24)
    }));
builder.Services.AddDbContext<DrugExplorerDbContext>(options => options.UseSqlServer(sql));
builder.Services.AddScoped<IMedicamentRepository, MedicamentRepo>();
builder.Services.AddScoped<IIndexBuilder, IndexBuilder>();
builder.Services.AddDrugExplorerProviders(builder.Configuration);
builder.Services.AddHostedService<IndexingWorker>();

var host = builder.Build();
await host.Services.GetRequiredService<IndexJobStore>().EnsureSchemaAsync(CancellationToken.None);
await host.RunAsync();
