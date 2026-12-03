using DrugExplorer.Application.Interfaces;
using DrugExplorer.Application.Services;
using DrugExplorer.Domain.Entities;
using DrugExplorer.Domain.Enums;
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
            new Drug { GenericName = "Aspirin", BrandName = "Example", Purpose = "pain", Warnings = "warning" },
            new Drug { GenericName = "aspirin", BrandName = "example", Purpose = "pain", Warnings = "warning" }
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
    public async Task ChunkFailureFailsTheWholeBuildAfterOtherChunksAreProcessed()
    {
        var drugs = new[] { new Drug { GenericName = "A", Purpose = "bad", Warnings = "good" } };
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
        var drugs = new[] { new Drug { GenericName = "A", Purpose = "text" } };
        var builder = CreateBuilder(drugs, new FakeWriter(), new FakeEmbeddings { Cancel = true });
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => builder.BuildAsync());
    }

    private static IndexBuilder CreateBuilder(Drug[] drugs, FakeWriter writer, FakeEmbeddings embeddings) =>
        new(new FakeRepository(drugs), embeddings, writer, NullLogger<IndexBuilder>.Instance);

    private sealed class FakeRepository(Drug[] drugs) : IMedicamentRepository
    {
        public Task<List<Drug>> GetPageAsync(int skip, int take, CancellationToken cancellationToken = default) =>
            Task.FromResult(drugs.Skip(skip).Take(take).ToList());
        public Task<Drug> InsertAsync(Drug drug, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Drug?> GetAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<HashSet<string>> GetExistingOpenFdaIdsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Dictionary<string, int>> GetGenericNameCountsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> AddRangeAsync(IEnumerable<Drug> drugs, CancellationToken cancellationToken = default) => throw new NotSupportedException();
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
        public Task EnsureIndexAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<HashSet<Guid>> GetExistingIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
            Task.FromResult(Existing.Intersect(ids).ToHashSet());
        public Task UpsertAsync(IReadOnlyCollection<VectorDocument> documents, CancellationToken cancellationToken = default)
        {
            Documents.AddRange(documents);
            return Task.CompletedTask;
        }
    }
}
