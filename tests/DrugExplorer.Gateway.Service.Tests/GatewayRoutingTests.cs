using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DrugExplorer.Gateway.Service.Tests;

[TestClass]
public sealed class GatewayRoutingTests
{
    [TestMethod]
    public async Task GetSearchRoutesToCatalogDestination()
    {
        await using var fixture = await GatewayFixture.StartAsync();

        using var response = await fixture.Client.GetAsync("/api/drugs/search?query=aspirin");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("catalog", await response.Content.ReadAsStringAsync());
        Assert.AreEqual("GET /api/drugs/search?query=aspirin", fixture.Catalog.LastRequest);
    }

    [TestMethod]
    public async Task PostSeedMedicamentsRoutesToCatalogDestination()
    {
        await using var fixture = await GatewayFixture.StartAsync();

        using var response = await fixture.Client.PostAsync("/api/drugs/seed-medicaments?targetCount=5", content: null);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("catalog", await response.Content.ReadAsStringAsync());
        Assert.AreEqual("POST /api/drugs/seed-medicaments?targetCount=5", fixture.Catalog.LastRequest);
    }

    [TestMethod]
    public async Task GetSemanticSearchRoutesToSemanticDestination()
    {
        await using var fixture = await GatewayFixture.StartAsync();

        using var response = await fixture.Client.GetAsync("/api/drugs/semantic-search?query=aspirin");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("semantic", await response.Content.ReadAsStringAsync());
        Assert.AreEqual("GET /api/drugs/semantic-search?query=aspirin", fixture.Semantic.LastRequest);
    }

    [TestMethod]
    public async Task PostCustomQuestionRoutesToSemanticDestination()
    {
        await using var fixture = await GatewayFixture.StartAsync();

        using var response = await fixture.Client.PostAsJsonAsync("/api/drugs/custom-question", new { question = "x" });

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("semantic", await response.Content.ReadAsStringAsync());
        Assert.AreEqual("POST /api/drugs/custom-question", fixture.Semantic.LastRequest);
    }

    [TestMethod]
    public async Task NotYetMigratedDrugsRouteFallsBackToLegacyMonolith()
    {
        await using var fixture = await GatewayFixture.StartAsync();

        using var response = await fixture.Client.PostAsync("/api/drugs/build-vector-index", content: null);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("legacy", await response.Content.ReadAsStringAsync());
        Assert.AreEqual("POST /api/drugs/build-vector-index", fixture.Legacy.LastRequest);
    }

    [TestMethod]
    public async Task HealthEndpointRespondsWithoutProxying()
    {
        await using var fixture = await GatewayFixture.StartAsync();

        using var response = await fixture.Client.GetAsync("/health");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.AreEqual("healthy", body.GetProperty("status").GetString());
        Assert.IsNull(fixture.Catalog.LastRequest);
        Assert.IsNull(fixture.Semantic.LastRequest);
        Assert.IsNull(fixture.Legacy.LastRequest);
    }

    [TestMethod]
    public async Task AllowsCrossOriginRequestsFromTheReactApp()
    {
        await using var fixture = await GatewayFixture.StartAsync();

        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/drugs/search?query=aspirin");
        preflight.Headers.Add("Origin", "http://localhost:3000");
        preflight.Headers.Add("Access-Control-Request-Method", "GET");
        using var response = await fixture.Client.SendAsync(preflight);

        Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode);
        Assert.AreEqual("http://localhost:3000", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    private sealed class DownstreamStub : IAsyncDisposable
    {
        private readonly WebApplication _app;

        public string? LastRequest { get; private set; }

        private DownstreamStub(WebApplication app) => _app = app;

        public string Address => _app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single();

        public static async Task<DownstreamStub> StartAsync(string name)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = ["--urls", "http://127.0.0.1:0"] });
            var app = builder.Build();
            var stub = new DownstreamStub(app);
            app.Run(async context =>
            {
                stub.LastRequest = $"{context.Request.Method} {context.Request.Path}{context.Request.QueryString}";
                await context.Response.WriteAsync(name);
            });
            await app.StartAsync();
            return stub;
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }

    private sealed class GatewayFixture(
        WebApplication gateway, HttpClient client, DownstreamStub catalog, DownstreamStub semantic, DownstreamStub legacy)
        : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;
        public DownstreamStub Catalog { get; } = catalog;
        public DownstreamStub Semantic { get; } = semantic;
        public DownstreamStub Legacy { get; } = legacy;

        public static async Task<GatewayFixture> StartAsync()
        {
            var catalog = await DownstreamStub.StartAsync("catalog");
            var semantic = await DownstreamStub.StartAsync("semantic");
            var legacy = await DownstreamStub.StartAsync("legacy");

            var app = Program.CreateApp(
                ["--urls", "http://127.0.0.1:0"],
                configureConfiguration: config => config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ReverseProxy:Clusters:catalog:Destinations:destination1:Address"] = catalog.Address,
                    ["ReverseProxy:Clusters:semantic:Destinations:destination1:Address"] = semantic.Address,
                    ["ReverseProxy:Clusters:legacy:Destinations:destination1:Address"] = legacy.Address
                }));
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            var client = new HttpClient { BaseAddress = new Uri(address) };
            return new GatewayFixture(app, client, catalog, semantic, legacy);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await gateway.DisposeAsync();
            await Catalog.DisposeAsync();
            await Semantic.DisposeAsync();
            await Legacy.DisposeAsync();
        }
    }
}
