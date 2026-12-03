namespace DrugExplorer.Indexing.Shared;

public interface IIndexJobOutbox
{
    Task<IReadOnlyList<IndexJob>> GetUnpublishedAsync(CancellationToken cancellationToken);
    Task MarkPublishedAsync(Guid jobId, CancellationToken cancellationToken);
}
