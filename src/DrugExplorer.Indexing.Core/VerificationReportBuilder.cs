using DrugExplorer.ProviderAbstractions.Interfaces;
using DrugExplorer.ProviderAbstractions.Models;
using IEmbeddingService = DrugExplorer.ProviderAbstractions.Interfaces.IEmbeddingService;

namespace DrugExplorer.Indexing.Core;

// One sample query embedded and searched against the vector store so a human can
// eyeball whether the returned chunks are topically relevant, not just present.
public sealed record SimilaritySampleResult(string Query, IReadOnlyList<VectorSearchHit> Hits);

public sealed record VerificationReport(
    DateTimeOffset GeneratedAtUtc,
    int SqlDrugsScanned,
    int SqlExpectedChunkCount,
    int QdrantPointCount,
    int QdrantPointsScanned,
    int QdrantMalformedEmbeddings,
    int QdrantDimensionMismatches,
    IReadOnlyCollection<int> QdrantDistinctDimensions,
    IReadOnlyList<SimilaritySampleResult> SimilaritySamples)
{
    // True when the backfill looks complete and consistent: SQL and Qdrant agree on
    // the chunk count and the sampled vectors are well-formed and correctly sized.
    public bool IsHealthy =>
        SqlExpectedChunkCount == QdrantPointCount
        && QdrantMalformedEmbeddings == 0
        && QdrantDimensionMismatches == 0;
}

public interface IVerificationReportBuilder
{
    Task<VerificationReport> BuildAsync(
        IReadOnlyList<string>? sampleQueries = null,
        int topK = 5,
        int inspectionSampleSize = 200,
        CancellationToken cancellationToken = default);
}

// Compares the chunk count the worker should have produced from SQL against what is
// actually stored in Qdrant, inspects a sample of stored vectors for structural
// problems, and runs a few representative similarity queries for manual review.
// This does not mutate either store; it is a read-only diagnostic (qdrant-migration.md).
public sealed class VerificationReportBuilder(
    IDrugRecordRepository repository,
    IVectorStore vectorStore,
    IVectorIndexInspector inspector,
    IEmbeddingService embeddings) : IVerificationReportBuilder
{
    private const int PageSize = 200;

    private static readonly string[] DefaultSampleQueries =
    [
        "pain relief",
        "do not use during pregnancy",
        "dosage for children",
        "common side effects and warnings",
        "active ingredient and uses"
    ];

    public async Task<VerificationReport> BuildAsync(
        IReadOnlyList<string>? sampleQueries = null,
        int topK = 5,
        int inspectionSampleSize = 200,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(topK);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inspectionSampleSize);

        var queries = sampleQueries is { Count: > 0 } ? sampleQueries : DefaultSampleQueries;

        var (drugsScanned, expectedChunkCount) = await CountSqlChunksAsync(cancellationToken);
        var qdrantCount = await vectorStore.CountAsync(cancellationToken);

        var samples = new List<SimilaritySampleResult>(queries.Count);
        int? dimension = null;
        foreach (var query in queries)
        {
            var vector = await embeddings.EmbedAsync(query, cancellationToken);
            dimension ??= vector.Length;
            var hits = await vectorStore.SearchAsync(vector, topK, cancellationToken);
            samples.Add(new SimilaritySampleResult(query, hits));
        }

        var health = await inspector.InspectAsync(
            dimension ?? throw new InvalidOperationException("At least one sample query is required to determine the embedding dimension."),
            inspectionSampleSize,
            cancellationToken);

        return new VerificationReport(
            DateTimeOffset.UtcNow,
            drugsScanned,
            expectedChunkCount,
            qdrantCount,
            health.PointsScanned,
            health.MalformedEmbeddings,
            health.DimensionMismatches,
            health.DistinctDimensions,
            samples);
    }

    // Mirrors DrugChunks usage in IndexBuilder, but only counts distinct chunk point
    // ids instead of embedding/upserting them; keep chunk derivation rules in sync.
    private async Task<(int DrugsScanned, int ExpectedChunkCount)> CountSqlChunksAsync(
        CancellationToken cancellationToken)
    {
        var scanned = 0;
        var seen = new HashSet<Guid>();

        for (var skip = 0; ; skip += PageSize)
        {
            var page = await repository.GetPageAsync(skip, PageSize, cancellationToken);
            if (page.Count == 0) break;
            scanned += page.Count;

            foreach (var drug in page)
            {
                var drugKey = DrugChunks.BuildDrugKey(drug.GenericName, drug.BrandName);
                if (drugKey.Length == 0) continue;

                foreach (var (chunkType, text) in DrugChunks.Extract(drug))
                {
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    seen.Add(DrugChunks.BuildPointId(drugKey, chunkType));
                }
            }
        }

        return (scanned, seen.Count);
    }
}
