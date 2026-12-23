-- Apply after indexing-jobs.sql, in the same database.
IF OBJECT_ID(N'dbo.IndexingJobs', N'U') IS NULL
    THROW 50000, 'Apply indexing-jobs.sql first.', 1;

IF OBJECT_ID(N'dbo.IndexingDeadLetterReplays', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.IndexingDeadLetterReplays (
        BusNamespace varchar(255) NOT NULL,
        QueueName varchar(260) NOT NULL,
        SequenceNumber bigint NOT NULL,
        OriginalJobId uniqueidentifier NOT NULL,
        OriginalMessageId uniqueidentifier NOT NULL,
        ReplayJobId uniqueidentifier NOT NULL,
        CreatedAtUtc datetimeoffset NOT NULL,
        CONSTRAINT PK_IndexingDeadLetterReplays PRIMARY KEY (BusNamespace, QueueName, SequenceNumber),
        CONSTRAINT UQ_IndexingDeadLetterReplays_OriginalJob UNIQUE (OriginalJobId),
        CONSTRAINT FK_IndexingDeadLetterReplays_OriginalJob FOREIGN KEY (OriginalJobId) REFERENCES dbo.IndexingJobs (JobId),
        CONSTRAINT FK_IndexingDeadLetterReplays_ReplayJob FOREIGN KEY (ReplayJobId) REFERENCES dbo.IndexingJobs (JobId)
    );
END;
