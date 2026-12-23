using DrugExplorer.Contracts.DrugCatalog;
using DrugExplorer.Domain.Models;

namespace DrugExplorer.DrugCatalog.Service.Persistence;

public interface ICatalogDrugRepository
{
    Task<int> AddSearchCandidatesAsync(IReadOnlyList<DrugCandidate> candidates, CancellationToken cancellationToken);

    Task<IReadOnlyList<DrugCatalogRecord>> GetCatalogPageAsync(int skip, int take, CancellationToken cancellationToken);

    Task<IReadOnlyList<DrugCatalogRecord>> GetCatalogDrugsByDrugKeyAsync(
        string drugKey,
        CancellationToken cancellationToken);
}
