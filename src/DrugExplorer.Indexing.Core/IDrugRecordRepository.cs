namespace DrugExplorer.Indexing.Core;

// Repository abstraction the index builder needs. Implemented outside Indexing.Core
// (currently by DrugExplorer.Indexing.Worker) so this project has no dependency on
// how or where drug records are stored.
public interface IDrugRecordRepository
{
    // Stable Id-ordered paging for full-table scans.
    Task<IReadOnlyList<DrugRecord>> GetPageAsync(int skip, int take, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DrugRecord>> GetByDrugKeyAsync(string drugKey, CancellationToken cancellationToken = default);
}
