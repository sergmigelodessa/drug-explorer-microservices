using DrugExplorer.Domain.Models;
using DrugExplorer.DrugCatalog.Service.Persistence;

namespace DrugExplorer.DrugCatalog.Service.Search;

public sealed class CatalogSearchIngestionService(
    ICatalogDrugRepository repository,
    ILogger<CatalogSearchIngestionService> logger) : ICatalogSearchIngestionService
{
    public async Task IngestAsync(IReadOnlyList<DrugCandidate> candidates, CancellationToken cancellationToken)
    {
        var inserted = await repository.AddSearchCandidatesAsync(candidates, cancellationToken);
        if (inserted > 0)
        {
            logger.LogInformation("Stored {Count} new OpenFDA search records in the Drug Catalog", inserted);
        }
    }
}
