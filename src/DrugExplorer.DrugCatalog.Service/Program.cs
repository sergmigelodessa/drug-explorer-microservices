using Azure.Messaging.ServiceBus;
using DrugExplorer.Application.Interfaces;
using DrugExplorer.Application.Services;
using DrugExplorer.DrugCatalog.Service.Api;
using DrugExplorer.DrugCatalog.Service.Database;
using DrugExplorer.DrugCatalog.Service.Messaging;
using DrugExplorer.DrugCatalog.Service.Persistence;
using DrugExplorer.DrugCatalog.Service.Search;
using DrugExplorer.DrugCatalog.Service.OpenFda.Clients;
using DrugExplorer.DrugCatalog.Service.OpenFda.Mappings;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("DrugCatalog")
    ?? throw new InvalidOperationException("ConnectionStrings:DrugCatalog is required.");
var internalApiKey = builder.Configuration["DrugCatalog:InternalApiKey"]
    ?? throw new InvalidOperationException("DrugCatalog:InternalApiKey is required.");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("ConnectionStrings:DrugCatalog must not be empty.");
if (string.IsNullOrWhiteSpace(internalApiKey))
    throw new InvalidOperationException("DrugCatalog:InternalApiKey must not be empty.");

builder.Services.AddControllers();
builder.Services.AddMemoryCache();
builder.Services.AddCors(options => options.AddPolicy("AllowReactApp", policy =>
    policy.WithOrigins("http://localhost:3000").AllowAnyMethod().AllowAnyHeader()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddDbContext<DrugCatalogDbContext>(options => options.UseSqlServer(connectionString));
builder.Services.AddScoped<CatalogSchemaInitializer>();
builder.Services.AddScoped<CatalogDrugRepository>();
builder.Services.AddScoped<IMedicamentRepository>(services => services.GetRequiredService<CatalogDrugRepository>());
builder.Services.AddScoped<IDrugIngestedOutbox>(services => services.GetRequiredService<CatalogDrugRepository>());
builder.Services.AddScoped<ICatalogDrugRepository>(services => services.GetRequiredService<CatalogDrugRepository>());

builder.Services.AddScoped<IDrugNormalizationService, DrugNormalizationService>();
builder.Services.AddScoped<IDrugGroupingService, DrugGroupingService>();
builder.Services.AddScoped<IOpenFdaMapper, OpenFdaMapper>();
builder.Services.AddHttpClient<IOpenFdaClient, OpenFdaClient>(client =>
{
    client.BaseAddress = new Uri("https://api.fda.gov/");
    client.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddScoped<CatalogSearchService>();
builder.Services.AddScoped<ICatalogSearchIngestionService, CatalogSearchIngestionService>();
builder.Services.AddScoped<IMedicamentSeedService, MedicamentSeedService>();
builder.Services.AddScoped<DrugResultMapper>();

var serviceBusConnectionString = builder.Configuration["ServiceBus:ConnectionString"];
var drugIngestedQueueName = builder.Configuration["ServiceBus:DrugIngestedQueueName"];
if (string.IsNullOrWhiteSpace(serviceBusConnectionString) != string.IsNullOrWhiteSpace(drugIngestedQueueName))
{
    throw new InvalidOperationException(
        "ServiceBus:ConnectionString and ServiceBus:DrugIngestedQueueName must both be configured or both be empty.");
}
if (!string.IsNullOrWhiteSpace(serviceBusConnectionString))
{
    builder.Services.AddSingleton(new ServiceBusClient(serviceBusConnectionString));
    builder.Services.AddSingleton(services =>
        services.GetRequiredService<ServiceBusClient>().CreateSender(drugIngestedQueueName!));
    builder.Services.AddHostedService<CatalogOutboxPublisher>();
}

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<CatalogSchemaInitializer>()
        .EnsureSchemaAsync(CancellationToken.None);
}

app.UseMiddleware<GlobalExceptionMiddleware>();
app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/internal"))
    {
        await next();
        return;
    }

    var providedKey = Encoding.UTF8.GetBytes(context.Request.Headers["X-DrugCatalog-Api-Key"].ToString());
    var expectedKey = Encoding.UTF8.GetBytes(internalApiKey);
    if (providedKey.Length != expectedKey.Length || !CryptographicOperations.FixedTimeEquals(providedKey, expectedKey))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    await next();
});
app.UseCors("AllowReactApp");
app.UseSwagger();
app.UseSwaggerUI();
app.MapGet("/health", async (DrugCatalogDbContext db, CancellationToken cancellationToken) =>
    await db.Database.CanConnectAsync(cancellationToken)
        ? Results.Ok(new { status = "healthy" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable));
app.MapControllers();
app.Run();
