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
        Action<IConfigurationBuilder>? configureConfiguration = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ApplicationName = typeof(Program).Assembly.FullName
        });
        configureConfiguration?.Invoke(builder.Configuration);

        builder.Services.AddCors(options => options.AddPolicy("AllowReactApp", policy =>
            policy.WithOrigins("http://localhost:3000").AllowAnyMethod().AllowAnyHeader()));
        builder.Services.AddReverseProxy()
            .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
        configureServices?.Invoke(builder.Services);

        var app = builder.Build();
        app.UseCors("AllowReactApp");
        app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));
        app.MapReverseProxy();
        return app;
    }
}
