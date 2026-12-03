namespace DrugExplorer.Indexing.Shared;

public interface IIndexJobStore
{
    Task<IndexJob?> GetAsync(Guid jobId, CancellationToken cancellationToken);
    Task MarkRunningAsync(Guid jobId, CancellationToken cancellationToken);
    Task MarkRetryAsync(Guid jobId, string error, bool final, CancellationToken cancellationToken);
    Task MarkCompletedAsync(Guid jobId, int scanned, int embedded, int skipped, int failed, CancellationToken cancellationToken);
}
