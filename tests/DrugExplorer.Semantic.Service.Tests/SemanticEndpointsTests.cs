using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DrugExplorer.ProviderAbstractions.Interfaces;
using DrugExplorer.ProviderAbstractions.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DrugExplorer.Semantic.Service.Tests;

[TestClass]
public sealed class SemanticEndpointsTests
{
    [TestMethod]
    public async Task SemanticSearchGroupsBestChunksAndMapsResponse()
    {
        var provider = new FakeProviders
        {
            Hits =
            [
                Hit("aspirin|bayer", "Bayer", "Purpose", "pain", 0.50001),
                Hit("aspirin|bayer", "Bayer", "Warnings", "warning", 0.91234),
                Hit("ibuprofen|advil", "Advil", "Purpose", "fever", 0.70006)
            ]
        };
        await using var host = await TestHost.StartAsync(provider);

        using var response = await host.Client.GetAsync("/api/drugs/semantic-search?query=aspirin&topK=2");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual("aspirin", body.GetProperty("query").GetString());
        var results = body.GetProperty("results");
        Assert.AreEqual(2, results.GetArrayLength());
        Assert.AreEqual("Bayer", results[0].GetProperty("brandName").GetString());
        Assert.AreEqual("Warnings", results[0].GetProperty("chunkType").GetString());
        Assert.AreEqual("warning", results[0].GetProperty("matchedText").GetString());
        Assert.AreEqual(0.9123, results[0].GetProperty("score").GetDouble());
        Assert.AreEqual("Advil", results[1].GetProperty("brandName").GetString());
        Assert.AreEqual(10, provider.LastTopK);
    }

    [TestMethod]
    public async Task RagUsesThresholdSourcesAndPrompt()
    {
        var provider = new FakeProviders
        {
            Hits =
            [
                Hit("aspirin|bayer", "Bayer", "Warnings", "ask a doctor", 0.35),
                Hit("other|other", "Other", "Purpose", "not relevant", 0.349)
            ],
            Answer = "Answer [1]."
        };
        await using var host = await TestHost.StartAsync(provider);

        using var response = await host.Client.PostAsJsonAsync(
            "/api/drugs/custom-question", new { question = "What are the warnings?" });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.IsTrue(body.GetProperty("grounded").GetBoolean());
        Assert.AreEqual("Answer [1].", body.GetProperty("answer").GetString());
        var sources = body.GetProperty("sources");
        Assert.AreEqual(1, sources.GetArrayLength());
        Assert.AreEqual("Warnings", sources[0].GetProperty("chunkType").GetString());
        Assert.AreEqual(0.35, sources[0].GetProperty("similarity").GetDouble());
        StringAssert.Contains(provider.Prompt!, "[1] Bayer (Warnings): ask a doctor");
        StringAssert.Contains(provider.Prompt!, "What are the warnings?");
        Assert.AreEqual(5, provider.LastTopK);
    }

    [TestMethod]
    public async Task EmptyIndexReturnsNoResultsAndUngroundedAnswerWithoutEmbedding()
    {
        var provider = new FakeProviders { Count = 0 };
        await using var host = await TestHost.StartAsync(provider);

        using var search = await host.Client.GetAsync("/api/drugs/semantic-search?query=aspirin");
        using var question = await host.Client.PostAsJsonAsync(
            "/api/drugs/custom-question", new { question = "What is aspirin?" });

        var results = await search.Content.ReadFromJsonAsync<JsonElement>();
        var answer = await question.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(0, results.GetProperty("results").GetArrayLength());
        Assert.IsFalse(answer.GetProperty("grounded").GetBoolean());
        StringAssert.Contains(answer.GetProperty("answer").GetString()!, "couldn't find reliable information");
        Assert.AreEqual(0, provider.EmbeddingCalls);
        Assert.IsNull(provider.Prompt);
    }

    [TestMethod]
    public async Task EmptyCompletionUsesExistingGroundedFallback()
    {
        var provider = new FakeProviders
        {
            Hits = [Hit("a|b", "Bayer", "Purpose", "pain", 0.8)],
            Answer = ""
        };
        await using var host = await TestHost.StartAsync(provider);

        using var response = await host.Client.PostAsJsonAsync(
            "/api/drugs/custom-question", new { question = "What is it?" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.IsTrue(body.GetProperty("grounded").GetBoolean());
        StringAssert.Contains(body.GetProperty("answer").GetString()!, "couldn't find reliable information");
        Assert.AreEqual(1, body.GetProperty("sources").GetArrayLength());
    }

    [TestMethod]
    public async Task RagDoesNotCallChatWhenAllHitsAreBelowThreshold()
    {
        var provider = new FakeProviders
        {
            Hits = [Hit("a|b", "Bayer", "Purpose", "pain", 0.349)]
        };
        await using var host = await TestHost.StartAsync(provider);

        using var response = await host.Client.PostAsJsonAsync(
            "/api/drugs/custom-question", new { question = "What is it?" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.IsFalse(body.GetProperty("grounded").GetBoolean());
        Assert.AreEqual(0, body.GetProperty("sources").GetArrayLength());
        Assert.IsNull(provider.Prompt);
    }

    [TestMethod]
    public async Task InvalidRequestsReturnCompatibleErrors()
    {
        await using var host = await TestHost.StartAsync(new FakeProviders());

        using var search = await host.Client.GetAsync("/api/drugs/semantic-search?query=a");
        using var topK = await host.Client.GetAsync("/api/drugs/semantic-search?query=aspirin&topK=51");
        using var question = await host.Client.PostAsJsonAsync(
            "/api/drugs/custom-question", new { question = "ab" });

        foreach (var response in new[] { search, topK, question })
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.AreEqual("INVALID_ARGUMENT", body.GetProperty("errorCode").GetString());
        }
    }

    [TestMethod]
    public async Task ProviderConnectionFailureReturnsExternalApiError()
    {
        var provider = new FakeProviders { CountFailure = true };
        await using var host = await TestHost.StartAsync(provider);

        using var response = await host.Client.GetAsync("/api/drugs/semantic-search?query=aspirin");

        Assert.AreEqual(HttpStatusCode.BadGateway, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual("EXTERNAL_API_ERROR", body.GetProperty("errorCode").GetString());
        Assert.AreEqual("API: Qdrant", body.GetProperty("details").GetString());
    }

    [TestMethod]
    public async Task ConfiguredProvidersServeRagThroughTheirHttpAdapters()
    {
        var qdrantPaths = new List<string>();
        var ollamaPaths = new List<string>();
        using var qdrantHandler = new StubHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            qdrantPaths.Add(path);
            return Task.FromResult(path.EndsWith("/count", StringComparison.Ordinal)
                ? JsonResponse(new { result = new { count = 1 } })
                : JsonResponse(new
                {
                    result = new[]
                    {
                        new
                        {
                            id = Guid.NewGuid().ToString(),
                            score = 0.9,
                            payload = new
                            {
                                drugKey = "aspirin|bayer", brandName = "Bayer",
                                genericName = "Aspirin", chunkType = "Warnings", chunkText = "Warning text"
                            }
                        }
                    }
                }));
        });
        using var ollamaHandler = new StubHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            ollamaPaths.Add(path);
            return Task.FromResult(path.EndsWith("/embeddings", StringComparison.Ordinal)
                ? JsonResponse(new { embedding = new[] { 1f } })
                : JsonResponse(new { response = "Answer [1]." }));
        });
        var app = Program.CreateApp(["--urls", "http://127.0.0.1:0"], services =>
        {
            services.AddHttpClient("DrugExplorer.Qdrant").ConfigurePrimaryHttpMessageHandler(() => qdrantHandler);
            services.AddHttpClient("DrugExplorer.Ollama").ConfigurePrimaryHttpMessageHandler(() => ollamaHandler);
            services.AddHttpClient("DrugExplorer.Ollama.Chat").ConfigurePrimaryHttpMessageHandler(() => ollamaHandler);
        });
        await app.StartAsync();
        await using var host = TestHost.FromStartedApp(app);

        using var response = await host.Client.PostAsJsonAsync(
            "/api/drugs/custom-question", new { question = "What are the warnings?" });

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual("Answer [1].", body.GetProperty("answer").GetString());
        Assert.AreEqual("Warning text", body.GetProperty("sources")[0].GetProperty("chunkText").GetString());
        CollectionAssert.AreEqual(new[] { "/collections/drug_chunks/points/count", "/collections/drug_chunks/points/search" }, qdrantPaths);
        CollectionAssert.AreEqual(new[] { "/api/embeddings", "/api/generate" }, ollamaPaths);
    }

    private static HttpResponseMessage JsonResponse<T>(T value) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private static VectorSearchHit Hit(string key, string brand, string type, string text, double score) =>
        new(Guid.NewGuid(), key, brand, "Generic", type, text, score);

    private sealed class FakeProviders : IVectorStore, IEmbeddingService, IChatCompletionService
    {
        public int Count { get; set; } = 1;
        public bool CountFailure { get; set; }
        public IReadOnlyList<VectorSearchHit> Hits { get; set; } = [];
        public string Answer { get; set; } = "answer";
        public int LastTopK { get; private set; }
        public int EmbeddingCalls { get; private set; }
        public string? Prompt { get; private set; }

        public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
            CountFailure ? throw new HttpRequestException("Qdrant unavailable") : Task.FromResult(Count);

        public Task<IReadOnlyList<VectorSearchHit>> SearchAsync(
            float[] queryVector, int topK, CancellationToken cancellationToken = default)
        {
            LastTopK = topK;
            return Task.FromResult(Hits);
        }

        public Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken = default)
        {
            EmbeddingCalls++;
            return Task.FromResult(new[] { 1f });
        }

        public Task<string> CompleteAsync(string prompt, CancellationToken cancellationToken = default)
        {
            Prompt = prompt;
            return Task.FromResult(Answer);
        }
    }

    private sealed class TestHost(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;

        public static async Task<TestHost> StartAsync(FakeProviders provider)
        {
            var app = Program.CreateApp(["--urls", "http://127.0.0.1:0"], services =>
            {
                services.RemoveAll<IVectorStore>();
                services.RemoveAll<IEmbeddingService>();
                services.RemoveAll<IChatCompletionService>();
                services.AddSingleton<IVectorStore>(provider);
                services.AddSingleton<IEmbeddingService>(provider);
                services.AddSingleton<IChatCompletionService>(provider);
            });
            await app.StartAsync();
            return FromStartedApp(app);
        }

        public static TestHost FromStartedApp(WebApplication app)
        {
            var addresses = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses;
            return new TestHost(app, new HttpClient { BaseAddress = new Uri(addresses.Single()) });
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }
}
