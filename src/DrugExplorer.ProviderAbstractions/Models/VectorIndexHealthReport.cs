namespace DrugExplorer.ProviderAbstractions.Models;

// Result of scanning a sample of stored vectors for structural problems that a plain
// count comparison would miss (NaN/Infinity/zero-length vectors, wrong dimensionality).
public sealed record VectorIndexHealthReport(
    int PointsScanned,
    int MalformedEmbeddings,
    int DimensionMismatches,
    IReadOnlyCollection<int> DistinctDimensions);
