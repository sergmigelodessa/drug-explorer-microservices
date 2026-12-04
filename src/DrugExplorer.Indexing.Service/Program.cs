using Azure.Messaging.ServiceBus;
using DrugExplorer.Indexing.Service;
using DrugExplorer.Indexing.Shared;

var builder = WebApplication.CreateBuilder(args);
var sql = builder.Configuration.GetConnectionString("Indexing")
    ?? throw new InvalidOperationException("ConnectionStrings:Indexing is required.");
var bus = builder.Configuration["ServiceBus:ConnectionString"]
    ?? throw new InvalidOperationException("ServiceBus:ConnectionString is required.");
var queue = builder.Configuration["ServiceBus:QueueName"]
    ?? throw new InvalidOperationException("ServiceBus:QueueName is required.");
if (string.IsNullOrWhiteSpace(sql) || string.IsNullOrWhiteSpace(bus) || string.IsNullOrWhiteSpace(queue))
    throw new InvalidOperationException("SQL connection, Service Bus connection and queue name must not be empty.");

builder.Services.AddSingleton(new IndexJobStore(sql));
builder.Services.AddSingleton<IIndexJobOutbox>(sp => sp.GetRequiredService<IndexJobStore>());
builder.Services.AddSingleton(new ServiceBusClient(bus));
builder.Services.AddSingleton(sp => sp.GetRequiredService<ServiceBusClient>().CreateSender(queue));
builder.Services.AddHostedService<OutboxPublisher>();

var app = builder.Build();
await app.Services.GetRequiredService<IndexJobStore>().EnsureSchemaAsync(CancellationToken.None);

app.MapPost("/indexing/jobs", async (IndexJobStore jobs, CancellationToken cancellationToken) =>
{
    var job = await jobs.CreateAsync(cancellationToken);
    return Results.Accepted($"/indexing/jobs/{job.JobId}", job);
});
app.MapGet("/indexing/jobs/{id:guid}", async (Guid id, IndexJobStore jobs, CancellationToken cancellationToken) =>
{
    var job = await jobs.GetAsync(id, cancellationToken);
    return job is null ? Results.NotFound() : Results.Ok(job);
});

app.Run();
