using DrugExplorer.Application.Interfaces;
using DrugExplorer.Application.Services;
using DrugExplorer.Providers.DependencyInjection;
using DrugExplorer.Semantic.Service;
using DrugExplorer.Semantic.Service.Api;
using Microsoft.Extensions.DependencyInjection;

public partial class Program
{
    public static async Task Main(string[] args)
    {
        var app = CreateApp(args);
        await app.RunAsync();
    }

    public static WebApplication CreateApp(
        string[] args,
        Action<IServiceCollection>? configureServices = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ApplicationName = typeof(Program).Assembly.FullName
        });
        builder.Services.AddControllers();
        builder.Services.AddCors(options => options.AddPolicy("AllowReactApp", policy =>
            policy.WithOrigins("http://localhost:3000").AllowAnyMethod().AllowAnyHeader()));
        builder.Services.AddDrugExplorerProviders(builder.Configuration);
        builder.Services.AddTransient<IEmbeddingService, EmbeddingAdapter>();
        builder.Services.AddTransient<IVectorStore, VectorStoreAdapter>();
        builder.Services.AddTransient<IAIModelClientService, ChatAdapter>();
        builder.Services.AddScoped<ISemanticSearchService, SemanticSearchService>();
        builder.Services.AddScoped<IRagCustomQuestionService, RagCustomQuestionService>();
        configureServices?.Invoke(builder.Services);

        var app = builder.Build();
        app.UseMiddleware<GlobalExceptionMiddleware>();
        app.UseCors("AllowReactApp");
        app.MapControllers();
        return app;
    }
}
