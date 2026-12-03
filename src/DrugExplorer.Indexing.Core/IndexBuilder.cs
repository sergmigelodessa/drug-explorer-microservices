using DrugExplorer.Application.Interfaces;
using DrugExplorer.Application.Services;
using DrugExplorer.Domain.Entities;
using DrugExplorer.Domain.Enums;
using DrugExplorer.ProviderAbstractions.Interfaces;
using DrugExplorer.ProviderAbstractions.Models;
using Microsoft.Extensions.Logging;
using IEmbeddingService = DrugExplorer.ProviderAbstractions.Interfaces.IEmbeddingService;
using IVectorIndexWriter = DrugExplorer.ProviderAbstractions.Interfaces.IVectorIndexWriter;

namespace DrugExplorer.Indexing.Core;

public interface IIndexBuilder
{
    Task<IndexBuildResult> BuildAsync(CancellationToken cancellationToken = default);
}

public sealed record IndexBuildResult(int DrugsScanned, int ChunksEmbedded, int ChunksSkippedExisting, int ChunksFailed);

public sealed class IndexBuildException(IndexBuildResult result)
    : Exception($"Indexing failed for {result.ChunksFailed} chunks.")
{
    public IndexBuildResult Result { get; } = result;
}

public sealed class IndexBuilder(
    IMedicamentRepository repository,
    IEmbeddingService embeddings,
    IVectorIndexWriter writer,
    ILogger<IndexBuilder> logger) : IIndexBuilder
{
    public async Task<IndexBuildResult> BuildAsync(CancellationToken cancellationToken = default)
    {
        const int pageSize = 100;
        var scanned = 0;
        var embedded = 0;
        var skipped = 0;
        var failed = 0;
        var seen = new HashSet<Guid>();

        await writer.EnsureIndexAsync(cancellationToken);
        for (var skip = 0; ; skip += pageSize)
        {
            var page = await repository.GetPageAsync(skip, pageSize, cancellationToken);
            if (page.Count == 0) break;
            scanned += page.Count;

            var pending = new List<(Guid Id, string DrugKey, Drug Drug, DrugChunkType ChunkType, string Text)>();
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

            var existing = await writer.GetExistingIdsAsync(pending.Select(item => item.Id).ToArray(), cancellationToken);
            foreach (var item in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (existing.Contains(item.Id))
                {
                    skipped++;
                    continue;
                }

                try
                {
                    var vector = await embeddings.EmbedAsync(item.Text, cancellationToken);
                    var document = new VectorDocument(item.Id, item.DrugKey, item.Drug.BrandName ?? string.Empty,
                        item.Drug.GenericName ?? string.Empty, item.ChunkType.ToString(), item.Text, vector);
                    await writer.UpsertAsync([document], cancellationToken);
                    embedded++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    logger.LogWarning(ex, "Failed to index chunk {ChunkType} of {DrugKey}", item.ChunkType, item.DrugKey);
                }
            }

            logger.LogInformation("Indexing progress: {Scanned} drugs, {Embedded} embedded, {Skipped} existing, {Failed} failed",
                scanned, embedded, skipped, failed);
        }

        var result = new IndexBuildResult(scanned, embedded, skipped, failed);
        if (failed > 0) throw new IndexBuildException(result);
        return result;
    }
}
