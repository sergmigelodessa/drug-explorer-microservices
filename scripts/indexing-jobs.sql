-- Apply once to the local SQL Server database used by the Indexing API and worker.
IF OBJECT_ID(N'dbo.IndexingJobs', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.IndexingJobs (
        JobId uniqueidentifier NOT NULL CONSTRAINT PK_IndexingJobs PRIMARY KEY,
        MessageId uniqueidentifier NOT NULL,
        CorrelationId uniqueidentifier NOT NULL,
        RequestedAtUtc datetimeoffset NOT NULL,
        Status varchar(20) NOT NULL,
        PublishedAtUtc datetimeoffset NULL,
        UpdatedAtUtc datetimeoffset NOT NULL,
        DrugsScanned int NULL,
        ChunksEmbedded int NULL,
        ChunksSkippedExisting int NULL,
        ChunksFailed int NULL,
        Error nvarchar(2000) NULL,
        CONSTRAINT UQ_IndexingJobs_MessageId UNIQUE (MessageId)
    );
    CREATE INDEX IX_IndexingJobs_Unpublished ON dbo.IndexingJobs (PublishedAtUtc, RequestedAtUtc);
END;
