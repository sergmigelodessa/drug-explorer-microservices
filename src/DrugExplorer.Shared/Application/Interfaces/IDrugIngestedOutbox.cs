namespace DrugExplorer.Application.Interfaces;

// Read side of the transactional outbox written by IMedicamentRepository when a drug is
// inserted. A background publisher (DrugIngestedOutboxPublisher) drains it into Service Bus.
public interface IDrugIngestedOutbox
{
    Task<IReadOnlyList<DrugIngestedOutboxItem>> GetUnpublishedAsync(int batchSize, CancellationToken cancellationToken = default);

    Task MarkPublishedAsync(Guid id, CancellationToken cancellationToken = default);
}

public sealed record DrugIngestedOutboxItem(Guid Id, Guid CorrelationId, string DrugKey, DateTimeOffset OccurredAtUtc);
