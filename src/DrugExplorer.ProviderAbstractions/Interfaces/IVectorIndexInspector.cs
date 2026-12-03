using DrugExplorer.ProviderAbstractions.Models;

namespace DrugExplorer.ProviderAbstractions.Interfaces;

// Diagnostic companion to IVectorStore: inspects stored vectors directly instead of
// only exposing counts/search results, so a verification report can flag malformed or
// mis-dimensioned embeddings that a plain count match would not reveal.
public interface IVectorIndexInspector
{
    Task<VectorIndexHealthReport> InspectAsync(
        int expectedDimension,
        int sampleSize,
        CancellationToken cancellationToken = default);
}
