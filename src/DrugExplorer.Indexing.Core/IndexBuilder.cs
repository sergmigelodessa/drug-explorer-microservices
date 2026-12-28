using DrugExplorer.ProviderAbstractions.Interfaces;
using DrugExplorer.ProviderAbstractions.Models;
using Microsoft.Extensions.Logging;
using IEmbeddingService = DrugExplorer.ProviderAbstractions.Interfaces.IEmbeddingService;
using IVectorIndexWriter = DrugExplorer.ProviderAbstractions.Interfaces.IVectorIndexWriter;

namespace DrugExplorer.Indexing.Core;

public interface IIndexBuilder
{
    Task<IndexBuildResult> BuildAsync(CancellationToken cancellationToken = default);

    Task<IndexBuildResult> BuildDrugAsync(string drugKey, CancellationToken cancellationToken = default);
}

public sealed record IndexBuildResult(int DrugsScanned, int ChunksEmbedded, int ChunksSkippedExisting, int ChunksFailed);

public sealed class IndexBuildException(IndexBuildResult result)
    : Exception($"Indexing failed for {result.ChunksFailed} chunks.")
{
    public IndexBuildResult Result { get; } = result;
}

public sealed class IndexBuilder(
    IDrugRecordRepository repository,
    IEmbeddingService embeddings,
    IVectorIndexWriter writer,
    ILogger<IndexBuilder> logger) : IIndexBuilder
{
    public async Task<IndexBuildResult> BuildAsync(CancellationToken cancellationToken = default)
    {
        const int pageSize = 100;
        var counts = new BuildCounts();
        var seen = new HashSet<Guid>();

        await writer.EnsureIndexAsync(cancellationToken);
        for (var skip = 0; ; skip += pageSize)
        {
            var page = await repository.GetPageAsync(skip, pageSize, cancellationToken);
            if (page.Count == 0) break;
            await IndexPageAsync(page, seen, counts, skipExisting: true, cancellationToken);
        }

        return CompleteBuild(counts);
    }

    public async Task<IndexBuildResult> BuildDrugAsync(string drugKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(drugKey);

        var counts = new BuildCounts();
        await writer.EnsureIndexAsync(cancellationToken);
        var drugs = await repository.GetByDrugKeyAsync(drugKey, cancellationToken);
        await IndexPageAsync(drugs, [], counts, skipExisting: false, cancellationToken);
        var result = CompleteBuild(counts);

        if (drugs.Count > 0)
        {
            var currentPointIds = drugs
                .SelectMany(drug => DrugChunks.Extract(drug)
                    .Where(chunk => !string.IsNullOrWhiteSpace(chunk.Text))
                    .Select(chunk => DrugChunks.BuildPointId(drugKey, chunk.ChunkType)))
                .ToHashSet();
            var stalePointIds = Enum.GetValues<DrugChunkType>()
                .Select(chunkType => DrugChunks.BuildPointId(drugKey, chunkType))
                .Where(id => !currentPointIds.Contains(id))
                .ToArray();

            await writer.DeleteAsync(stalePointIds, cancellationToken);
        }

        return result;
    }

    private async Task IndexPageAsync(
        IReadOnlyList<DrugRecord> page,
        HashSet<Guid> seen,
        BuildCounts counts,
        bool skipExisting,
        CancellationToken cancellationToken)
    {
        counts.DrugsScanned += page.Count;
        var pending = new List<(Guid Id, string DrugKey, DrugRecord Drug, DrugChunkType ChunkType, string Text)>();
        foreach (var drug in page)
        {
            var drugKey = DrugChunks.BuildDrugKey(drug.GenericName, drug.BrandName);
            if (drugKey.Length == 0) continue;

            foreach (var (chunkType, text) in DrugChunks.Extract(drug))
            {
                if (string.IsNullOrWhiteSpace(text)) continue;
                var id = DrugChunks.BuildPointId(drugKey, chunkType);
                if (seen.Add(id)) pending.Add((id, drugKey, drug, chunkType, text));
            }
        }

        HashSet<Guid> existing = skipExisting
            ? await writer.GetExistingIdsAsync(pending.Select(item => item.Id).ToArray(), cancellationToken)
            : [];
        foreach (var item in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (existing.Contains(item.Id))
            {
                counts.ChunksSkippedExisting++;
                continue;
            }

            try
            {
                var vector = await embeddings.EmbedAsync(item.Text, cancellationToken);
                var document = new VectorDocument(item.Id, item.DrugKey, item.Drug.BrandName ?? string.Empty,
                    item.Drug.GenericName ?? string.Empty, item.ChunkType.ToString(), item.Text, vector);
                await writer.UpsertAsync([document], cancellationToken);
                counts.ChunksEmbedded++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                counts.ChunksFailed++;
                logger.LogWarning(ex, "Failed to index chunk {ChunkType} of {DrugKey}", item.ChunkType, item.DrugKey);
            }
        }

        logger.LogInformation("Indexing progress: {Scanned} drugs, {Embedded} embedded, {Skipped} existing, {Failed} failed",
            counts.DrugsScanned, counts.ChunksEmbedded, counts.ChunksSkippedExisting, counts.ChunksFailed);
    }

    private static IndexBuildResult CompleteBuild(BuildCounts counts)
    {
        var result = new IndexBuildResult(
            counts.DrugsScanned,
            counts.ChunksEmbedded,
            counts.ChunksSkippedExisting,
            counts.ChunksFailed);
        if (counts.ChunksFailed > 0) throw new IndexBuildException(result);
        return result;
    }

    private sealed class BuildCounts
    {
        public int DrugsScanned { get; set; }
        public int ChunksEmbedded { get; set; }
        public int ChunksSkippedExisting { get; set; }
        public int ChunksFailed { get; set; }
    }
}
