using DrugExplorer.Domain.Models;

namespace DrugExplorer.DrugCatalog.Service.Search;

public interface ICatalogSearchIngestionService
{
    Task IngestAsync(IReadOnlyList<DrugCandidate> candidates, CancellationToken cancellationToken);
}
