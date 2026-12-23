using DrugExplorer.ProviderAbstractions.Models;
using IEmbeddingService = DrugExplorer.ProviderAbstractions.Interfaces.IEmbeddingService;
using IVectorIndexInspector = DrugExplorer.ProviderAbstractions.Interfaces.IVectorIndexInspector;
using IVectorStore = DrugExplorer.ProviderAbstractions.Interfaces.IVectorStore;

namespace DrugExplorer.Indexing.Core.Tests;

[TestClass]
public sealed class VerificationReportBuilderTests
{
    [TestMethod]
    public async Task BuildAsyncCountsDistinctChunksAcrossDrugsWithTheSameKey()
    {
        var drugs = new[]
        {
            NewDrug(genericName: "Aspirin", brandName: "Example", purpose: "pain", warnings: "warning"),
            NewDrug(genericName: "aspirin", brandName: "example", purpose: "pain", warnings: "warning"),
            NewDrug(genericName: null, brandName: null, purpose: "orphan")
        };
        var vectorStore = new FakeVectorStore { Count = 2 };
        var builder = CreateBuilder(drugs, vectorStore, new FakeInspector(), new FakeEmbeddings());

        var report = await builder.BuildAsync();

        Assert.AreEqual(3, report.SqlDrugsScanned);
        Assert.AreEqual(2, report.SqlExpectedChunkCount);
        Assert.AreEqual(2, report.QdrantPointCount);
        Assert.IsTrue(report.IsHealthy);
    }

    [TestMethod]
    public async Task BuildAsyncIsUnhealthyWhenCountsDoNotMatch()
    {
        var drugs = new[] { NewDrug(genericName: "A", purpose: "pain") };
        var vectorStore = new FakeVectorStore { Count = 0 };
        var builder = CreateBuilder(drugs, vectorStore, new FakeInspector(), new FakeEmbeddings());

        var report = await builder.BuildAsync();

        Assert.AreEqual(1, report.SqlExpectedChunkCount);
        Assert.AreEqual(0, report.QdrantPointCount);
        Assert.IsFalse(report.IsHealthy);
    }

    [TestMethod]
    public async Task BuildAsyncIsUnhealthyWhenInspectorFindsProblems()
    {
        var drugs = new[] { NewDrug(genericName: "A", purpose: "pain") };
        var vectorStore = new FakeVectorStore { Count = 1 };
        var inspector = new FakeInspector
        {
            Report = new VectorIndexHealthReport(10, MalformedEmbeddings: 1, DimensionMismatches: 0, DistinctDimensions: [1])
        };
        var builder = CreateBuilder(drugs, vectorStore, inspector, new FakeEmbeddings());

        var report = await builder.BuildAsync();

        Assert.IsFalse(report.IsHealthy);
        Assert.AreEqual(1, report.QdrantMalformedEmbeddings);
    }

    [TestMethod]
    public async Task BuildAsyncRunsOneSimilaritySampleForEachQueryAndUsesDefaultsWhenNoneGiven()
    {
        var drugs = new[] { NewDrug(genericName: "A", purpose: "pain") };
        var hit = new VectorSearchHit(Guid.NewGuid(), "a", "Brand", "Generic", "Purpose", "text", 0.9);
        var vectorStore = new FakeVectorStore { Count = 1, Hits = [hit] };
        var builder = CreateBuilder(drugs, vectorStore, new FakeInspector(), new FakeEmbeddings());

        var report = await builder.BuildAsync();

        Assert.IsGreaterThan(1, report.SimilaritySamples.Count);
        foreach (var sample in report.SimilaritySamples)
        {
            Assert.HasCount(1, sample.Hits);
            Assert.AreEqual(hit.Id, sample.Hits[0].Id);
        }
    }

    [TestMethod]
    public async Task BuildAsyncUsesCustomSampleQueriesAndTopKWhenProvided()
    {
        var drugs = new[] { NewDrug(genericName: "A", purpose: "pain") };
        var vectorStore = new FakeVectorStore { Count = 1 };
        var builder = CreateBuilder(drugs, vectorStore, new FakeInspector(), new FakeEmbeddings());

        var report = await builder.BuildAsync(sampleQueries: ["custom query"], topK: 3);

        Assert.HasCount(1, report.SimilaritySamples);
        Assert.AreEqual("custom query", report.SimilaritySamples[0].Query);
        Assert.AreEqual(3, vectorStore.LastTopK);
    }

    [TestMethod]
    public async Task BuildAsyncPassesEmbeddingDimensionToInspector()
    {
        var drugs = new[] { NewDrug(genericName: "A", purpose: "pain") };
        var vectorStore = new FakeVectorStore { Count = 1 };
        var inspector = new FakeInspector();
        var builder = CreateBuilder(drugs, vectorStore, inspector, new FakeEmbeddings { VectorSize = 4 });

        await builder.BuildAsync(sampleQueries: ["custom query"]);

        Assert.AreEqual(4, inspector.LastExpectedDimension);
    }

    private static DrugRecord NewDrug(
        string? genericName = null,
        string? brandName = null,
        string? purpose = null,
        string? warnings = null) =>
        new(Guid.NewGuid(), genericName, brandName, purpose, warnings, null, null, null, null, null, null);

    private static VerificationReportBuilder CreateBuilder(
        DrugRecord[] drugs, FakeVectorStore vectorStore, FakeInspector inspector, FakeEmbeddings embeddings) =>
        new(new FakeRepository(drugs), vectorStore, inspector, embeddings);

    private sealed class FakeRepository(DrugRecord[] drugs) : IDrugRecordRepository
    {
        public Task<IReadOnlyList<DrugRecord>> GetPageAsync(int skip, int take, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DrugRecord>>(drugs.Skip(skip).Take(take).ToList());

        public Task<IReadOnlyList<DrugRecord>> GetByDrugKeyAsync(
            string drugKey,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DrugRecord>>(drugs
                .Where(drug => DrugChunks.BuildDrugKey(drug.GenericName, drug.BrandName) == drugKey)
                .ToList());
    }

    private sealed class FakeEmbeddings : IEmbeddingService
    {
        public int VectorSize { get; set; } = 1;
        public Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken = default) =>
            Task.FromResult(new float[VectorSize]);
    }

    private sealed class FakeVectorStore : IVectorStore
    {
        public int Count { get; set; }
        public IReadOnlyList<VectorSearchHit> Hits { get; set; } = [];
        public int LastTopK { get; private set; }

        public Task<int> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult(Count);

        public Task<IReadOnlyList<VectorSearchHit>> SearchAsync(
            float[] queryVector, int topK, CancellationToken cancellationToken = default)
        {
            LastTopK = topK;
            return Task.FromResult(Hits);
        }
    }

    private sealed class FakeInspector : IVectorIndexInspector
    {
        public VectorIndexHealthReport Report { get; set; } = new(0, 0, 0, []);
        public int LastExpectedDimension { get; private set; }

        public Task<VectorIndexHealthReport> InspectAsync(
            int expectedDimension, int sampleSize, CancellationToken cancellationToken = default)
        {
            LastExpectedDimension = expectedDimension;
            return Task.FromResult(Report);
        }
    }
}
