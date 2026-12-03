namespace DrugExplorer.Indexing.Shared;

public sealed record IndexJob(
    Guid JobId,
    Guid MessageId,
    Guid CorrelationId,
    DateTimeOffset RequestedAtUtc,
    string Status,
    DateTimeOffset? PublishedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    int? DrugsScanned,
    int? ChunksEmbedded,
    int? ChunksSkippedExisting,
    int? ChunksFailed,
    string? Error);
