IF SCHEMA_ID(N'DrugCatalog') IS NULL
    EXEC(N'CREATE SCHEMA [DrugCatalog]');

IF OBJECT_ID(N'[DrugCatalog].[Drugs]', N'U') IS NULL
BEGIN
    CREATE TABLE [DrugCatalog].[Drugs] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_DrugCatalog_Drugs] PRIMARY KEY,
        [OpenFdaId] nvarchar(256) NULL,
        [SetId] nvarchar(256) NULL,
        [EffectiveTime] nvarchar(32) NULL,
        [Version] nvarchar(32) NULL,
        [BrandName] nvarchar(512) NULL,
        [GenericName] nvarchar(512) NULL,
        [ManufacturerName] nvarchar(512) NULL,
        [DosageForm] nvarchar(256) NULL,
        [Route] nvarchar(256) NULL,
        [ProductNdc] nvarchar(256) NULL,
        [PackageNdc] nvarchar(256) NULL,
        [ProductType] nvarchar(256) NULL,
        [SubstanceName] nvarchar(512) NULL,
        [Rxcui] nvarchar(256) NULL,
        [SplId] nvarchar(256) NULL,
        [SplSetId] nvarchar(256) NULL,
        [IsOriginalPackager] bit NULL,
        [PharmClassMoa] nvarchar(1024) NULL,
        [PharmClassCs] nvarchar(1024) NULL,
        [PharmClassEpc] nvarchar(1024) NULL,
        [Unii] nvarchar(256) NULL,
        [ActiveIngredient] nvarchar(max) NULL,
        [Purpose] nvarchar(max) NULL,
        [IndicationsAndUsage] nvarchar(max) NULL,
        [Warnings] nvarchar(max) NULL,
        [DoNotUse] nvarchar(max) NULL,
        [AskDoctor] nvarchar(max) NULL,
        [AskDoctorOrPharmacist] nvarchar(max) NULL,
        [WhenUsing] nvarchar(max) NULL,
        [StopUse] nvarchar(max) NULL,
        [PregnancyOrBreastFeeding] nvarchar(max) NULL,
        [KeepOutOfReachOfChildren] nvarchar(max) NULL,
        [DosageAndAdministration] nvarchar(max) NULL,
        [DosageAndAdministrationTable] nvarchar(max) NULL,
        [InactiveIngredient] nvarchar(max) NULL,
        [SplProductDataElements] nvarchar(max) NULL,
        [SplUnclassifiedSection] nvarchar(max) NULL,
        [PackageLabelPrincipalDisplayPanel] nvarchar(max) NULL,
        [RecentMajorChanges] nvarchar(max) NULL,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_DrugCatalog_Drugs_CreatedAt] DEFAULT GETUTCDATE(),
        [UpdatedAt] datetime2 NOT NULL CONSTRAINT [DF_DrugCatalog_Drugs_UpdatedAt] DEFAULT GETUTCDATE()
    );

    CREATE INDEX [IX_DrugCatalog_Drugs_SetId] ON [DrugCatalog].[Drugs] ([SetId]);
    CREATE UNIQUE INDEX [IX_DrugCatalog_Drugs_OpenFdaId]
        ON [DrugCatalog].[Drugs] ([OpenFdaId]) WHERE [OpenFdaId] IS NOT NULL;
END;

IF OBJECT_ID(N'[DrugCatalog].[DrugIngestedOutboxMessages]', N'U') IS NULL
BEGIN
    CREATE TABLE [DrugCatalog].[DrugIngestedOutboxMessages] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_DrugCatalog_DrugIngestedOutboxMessages] PRIMARY KEY,
        [CorrelationId] uniqueidentifier NOT NULL,
        [DrugKey] nvarchar(512) NOT NULL,
        [OccurredAtUtc] datetimeoffset NOT NULL,
        [PublishedAtUtc] datetimeoffset NULL
    );

    CREATE INDEX [IX_DrugCatalog_DrugIngestedOutboxMessages_PublishedAtUtc]
        ON [DrugCatalog].[DrugIngestedOutboxMessages] ([PublishedAtUtc], [OccurredAtUtc]);
END;
