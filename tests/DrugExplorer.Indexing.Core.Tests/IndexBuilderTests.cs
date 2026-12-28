using DrugExplorer.ProviderAbstractions.Models;
using Microsoft.Extensions.Logging.Abstractions;
using IEmbeddingService = DrugExplorer.ProviderAbstractions.Interfaces.IEmbeddingService;
using IVectorIndexWriter = DrugExplorer.ProviderAbstractions.Interfaces.IVectorIndexWriter;

namespace DrugExplorer.Indexing.Core.Tests;

[TestClass]
public sealed class IndexBuilderTests
{
    [TestMethod]
    public async Task ReusesExistingIdsAndDeduplicatesAcrossDrugs()
    {
        var drugs = new[] {
            NewDrug(genericName: "Aspirin", brandName: "Example", purpose: "pain", warnings: "warning"),
            NewDrug(genericName: "aspirin", brandName: "example", purpose: "pain", warnings: "warning")
        };
        var existingId = DrugChunks.BuildPointId("aspirin|example", DrugChunkType.Purpose);
        var writer = new FakeWriter { Existing = [existingId] };
        var result = await CreateBuilder(drugs, writer, new FakeEmbeddings()).BuildAsync();

        Assert.AreEqual(2, result.DrugsScanned);
        Assert.AreEqual(1, result.ChunksSkippedExisting);
        Assert.AreEqual(1, result.ChunksEmbedded);
        Assert.HasCount(1, writer.Documents);
        Assert.AreEqual(DrugChunks.BuildPointId("aspirin|example", DrugChunkType.Warnings), writer.Documents[0].Id);
        Assert.AreEqual("Warnings", writer.Documents[0].ChunkType);
        Assert.AreEqual("warning", writer.Documents[0].ChunkText);
    }

    [TestMethod]
    public async Task BuildDrugRefreshesExistingPointForTheRequestedDrugKey()
    {
        var drug = NewDrug(genericName: "Aspirin", brandName: "Example", purpose: "updated purpose");
        var pointId = DrugChunks.BuildPointId("aspirin|example", DrugChunkType.Purpose);
        var writer = new FakeWriter { Existing = [pointId] };
        var builder = CreateBuilder([drug], writer, new FakeEmbeddings());

        var result = await builder.BuildDrugAsync("aspirin|example");

        Assert.AreEqual(1, result.DrugsScanned);
        Assert.AreEqual(1, result.ChunksEmbedded);
        Assert.AreEqual(0, result.ChunksSkippedExisting);
        Assert.HasCount(1, writer.Documents);
        Assert.AreEqual(pointId, writer.Documents[0].Id);
        Assert.AreEqual("updated purpose", writer.Documents[0].ChunkText);
    }

    [TestMethod]
    public async Task BuildDrugDeletesPointsForSectionsMissingFromCatalogRecord()
    {
        var drug = NewDrug(genericName: "Aspirin", brandName: "Example", purpose: "current purpose");
        var writer = new FakeWriter();
        var result = await CreateBuilder([drug], writer, new FakeEmbeddings())
            .BuildDrugAsync("aspirin|example");
        var expectedStaleIds = Enum.GetValues<DrugChunkType>()
            .Where(chunkType => chunkType != DrugChunkType.Purpose)
            .Select(chunkType => DrugChunks.BuildPointId("aspirin|example", chunkType))
            .ToHashSet();

        Assert.AreEqual(1, result.ChunksEmbedded);
        CollectionAssert.AreEquivalent(expectedStaleIds.ToArray(), writer.DeletedIds.ToArray());
    }

    [TestMethod]
    public async Task BuildDrugKeepsSectionsPresentAcrossMultipleCatalogRecords()
    {
        var drugs = new[]
        {
            NewDrug(genericName: "Aspirin", brandName: "Example", purpose: "purpose"),
            NewDrug(genericName: "Aspirin", brandName: "Example", warnings: "warning")
        };
        var writer = new FakeWriter();

        await CreateBuilder(drugs, writer, new FakeEmbeddings()).BuildDrugAsync("aspirin|example");

        var expectedStaleIds = Enum.GetValues<DrugChunkType>()
            .Where(chunkType => chunkType is not DrugChunkType.Purpose and not DrugChunkType.Warnings)
            .Select(chunkType => DrugChunks.BuildPointId("aspirin|example", chunkType))
            .ToHashSet();
        Assert.HasCount(2, writer.Documents);
        CollectionAssert.AreEquivalent(expectedStaleIds.ToArray(), writer.DeletedIds.ToArray());
    }

    [TestMethod]
    public async Task BuildDrugDoesNotDeletePointsWhenCatalogRecordIsMissing()
    {
        var writer = new FakeWriter();

        await CreateBuilder([], writer, new FakeEmbeddings()).BuildDrugAsync("aspirin|example");

        Assert.IsEmpty(writer.DeletedIds);
    }

    [TestMethod]
    public async Task BuildDrugDoesNotDeleteStalePointsWhenEmbeddingFails()
    {
        var drug = NewDrug(genericName: "Aspirin", brandName: "Example", purpose: "bad");
        var writer = new FakeWriter();
        var builder = CreateBuilder([drug], writer, new FakeEmbeddings { FailText = "bad" });

        await Assert.ThrowsExactlyAsync<IndexBuildException>(
            () => builder.BuildDrugAsync("aspirin|example"));

        Assert.IsEmpty(writer.DeletedIds);
    }

    [TestMethod]
    public async Task ChunkFailureFailsTheWholeBuildAfterOtherChunksAreProcessed()
    {
        var drugs = new[] { NewDrug(genericName: "A", purpose: "bad", warnings: "good") };
        var writer = new FakeWriter();
        var builder = CreateBuilder(drugs, writer, new FakeEmbeddings { FailText = "bad" });

        var error = await Assert.ThrowsExactlyAsync<IndexBuildException>(() => builder.BuildAsync());

        Assert.AreEqual(1, error.Result.ChunksFailed);
        Assert.AreEqual(1, error.Result.ChunksEmbedded);
        Assert.HasCount(1, writer.Documents);
    }

    [TestMethod]
    public async Task CancellationIsNotReportedAsChunkFailure()
    {
        var drugs = new[] { NewDrug(genericName: "A", purpose: "text") };
        var builder = CreateBuilder(drugs, new FakeWriter(), new FakeEmbeddings { Cancel = true });
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => builder.BuildAsync());
    }

    private static DrugRecord NewDrug(
        string? genericName = null,
        string? brandName = null,
        string? purpose = null,
        string? warnings = null) =>
        new(Guid.NewGuid(), genericName, brandName, purpose, warnings, null, null, null, null, null, null);

    private static IndexBuilder CreateBuilder(DrugRecord[] drugs, FakeWriter writer, FakeEmbeddings embeddings) =>
        new(new FakeRepository(drugs), embeddings, writer, NullLogger<IndexBuilder>.Instance);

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
        public string? FailText { get; set; }
        public bool Cancel { get; set; }
        public Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken = default)
        {
            if (Cancel) throw new OperationCanceledException();
            if (text == FailText) throw new InvalidOperationException("Embedding failed");
            return Task.FromResult(new[] { 1f });
        }
    }

    private sealed class FakeWriter : IVectorIndexWriter
    {
        public HashSet<Guid> Existing { get; set; } = [];
        public List<VectorDocument> Documents { get; } = [];
        public List<Guid> DeletedIds { get; } = [];
        public Task EnsureIndexAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<HashSet<Guid>> GetExistingIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
            Task.FromResult(Existing.Intersect(ids).ToHashSet());
        public Task UpsertAsync(IReadOnlyCollection<VectorDocument> documents, CancellationToken cancellationToken = default)
        {
            Documents.AddRange(documents);
            return Task.CompletedTask;
        }
        public Task DeleteAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
        {
            DeletedIds.AddRange(ids);
            return Task.CompletedTask;
        }
    }
}
