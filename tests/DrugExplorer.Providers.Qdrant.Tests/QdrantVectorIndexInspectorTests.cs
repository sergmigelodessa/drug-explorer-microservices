using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using DrugExplorer.Providers.Qdrant;

namespace DrugExplorer.Providers.Qdrant.Tests;

[TestClass]
public sealed class QdrantVectorIndexInspectorTests
{
    [TestMethod]
    public async Task InspectAsyncCountsWellFormedVectors()
    {
        var handler = new StubHttpMessageHandler([
            (_, _) => Task.FromResult(ScrollResponse(
                points: [("1", Vector(3)), ("2", Vector(3))],
                nextPageOffset: null))
        ]);
        using var httpClient = CreateClient(handler);
        var inspector = CreateInspector(httpClient);

        var report = await inspector.InspectAsync(expectedDimension: 3, sampleSize: 200);

        Assert.AreEqual(2, report.PointsScanned);
        Assert.AreEqual(0, report.MalformedEmbeddings);
        Assert.AreEqual(0, report.DimensionMismatches);
        CollectionAssert.AreEquivalent(new[] { 3 }, report.DistinctDimensions.ToArray());
    }

    [TestMethod]
    public async Task InspectAsyncFlagsNaNAndInfinityAsMalformed()
    {
        var handler = new StubHttpMessageHandler([
            (_, _) => Task.FromResult(ScrollResponse(
                points: [("1", [1f, float.NaN, 3f]), ("2", [1f, float.PositiveInfinity, 3f])],
                nextPageOffset: null))
        ]);
        using var httpClient = CreateClient(handler);
        var inspector = CreateInspector(httpClient);

        var report = await inspector.InspectAsync(expectedDimension: 3, sampleSize: 200);

        Assert.AreEqual(2, report.PointsScanned);
        Assert.AreEqual(2, report.MalformedEmbeddings);
        Assert.AreEqual(0, report.DimensionMismatches);
    }

    [TestMethod]
    public async Task InspectAsyncFlagsAllZeroVectorAsMalformed()
    {
        var handler = new StubHttpMessageHandler([
            (_, _) => Task.FromResult(ScrollResponse(
                points: [("1", [0f, 0f, 0f])],
                nextPageOffset: null))
        ]);
        using var httpClient = CreateClient(handler);
        var inspector = CreateInspector(httpClient);

        var report = await inspector.InspectAsync(expectedDimension: 3, sampleSize: 200);

        Assert.AreEqual(1, report.MalformedEmbeddings);
        Assert.AreEqual(0, report.DimensionMismatches);
    }

    [TestMethod]
    public async Task InspectAsyncFlagsWrongDimensionWithoutCountingItAsMalformed()
    {
        var handler = new StubHttpMessageHandler([
            (_, _) => Task.FromResult(ScrollResponse(
                points: [("1", Vector(5))],
                nextPageOffset: null))
        ]);
        using var httpClient = CreateClient(handler);
        var inspector = CreateInspector(httpClient);

        var report = await inspector.InspectAsync(expectedDimension: 3, sampleSize: 200);

        Assert.AreEqual(0, report.MalformedEmbeddings);
        Assert.AreEqual(1, report.DimensionMismatches);
        CollectionAssert.AreEquivalent(new[] { 5 }, report.DistinctDimensions.ToArray());
    }

    [TestMethod]
    public async Task InspectAsyncFollowsPaginationUntilSampleSizeIsReached()
    {
        JsonElement firstOffset = default;
        var handler = new StubHttpMessageHandler([
            (_, _) => Task.FromResult(ScrollResponse(
                points: [("1", Vector(3)), ("2", Vector(3))],
                nextPageOffset: "2")),
            async (request, cancellationToken) =>
            {
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
                firstOffset = body.GetProperty("offset");
                return ScrollResponse(points: [("3", Vector(3))], nextPageOffset: null);
            }
        ]);
        using var httpClient = CreateClient(handler);
        var inspector = CreateInspector(httpClient);

        var report = await inspector.InspectAsync(expectedDimension: 3, sampleSize: 200);

        Assert.AreEqual(3, report.PointsScanned);
        Assert.HasCount(2, handler.Requests);
        Assert.AreEqual("2", firstOffset.GetString());
    }

    [TestMethod]
    public async Task InspectAsyncStopsOnceSampleSizeIsReached()
    {
        var handler = new StubHttpMessageHandler([
            (_, _) => Task.FromResult(ScrollResponse(
                points: [("1", Vector(3)), ("2", Vector(3))],
                nextPageOffset: "2"))
        ]);
        using var httpClient = CreateClient(handler);
        var inspector = CreateInspector(httpClient);

        var report = await inspector.InspectAsync(expectedDimension: 3, sampleSize: 2);

        Assert.AreEqual(2, report.PointsScanned);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task InspectAsyncReturnsEmptyReportWhenCollectionIsMissing()
    {
        var handler = new StubHttpMessageHandler([
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))
        ]);
        using var httpClient = CreateClient(handler);
        var inspector = CreateInspector(httpClient);

        var report = await inspector.InspectAsync(expectedDimension: 3, sampleSize: 200);

        Assert.AreEqual(0, report.PointsScanned);
        Assert.AreEqual(0, report.MalformedEmbeddings);
        Assert.AreEqual(0, report.DimensionMismatches);
        Assert.IsEmpty(report.DistinctDimensions);
    }

    private static float[] Vector(int size) => Enumerable.Range(0, size).Select(i => (float)(i + 1)).ToArray();

    private static readonly JsonSerializerOptions AllowNamedFloatOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    private static HttpResponseMessage ScrollResponse(
        (string Id, float[] Vector)[] points,
        string? nextPageOffset) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(
                new
                {
                    result = new
                    {
                        points = points.Select(point => new { id = point.Id, vector = point.Vector }).ToArray(),
                        next_page_offset = nextPageOffset
                    }
                },
                options: AllowNamedFloatOptions)
        };

    private static HttpClient CreateClient(StubHttpMessageHandler handler) =>
        new(handler) { BaseAddress = new Uri("http://localhost:6333/") };

    private static QdrantVectorIndexInspector CreateInspector(HttpClient httpClient) =>
        new(httpClient, new QdrantOptions());

    private sealed class StubHttpMessageHandler(
        IReadOnlyList<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> responders)
        : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var index = Requests.Count;
            Requests.Add(request);
            return await responders[Math.Min(index, responders.Count - 1)](request, cancellationToken);
        }
    }
}
