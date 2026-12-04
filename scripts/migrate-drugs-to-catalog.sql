-- Run against the same SQL Server database as dbo.Drugs after DrugCatalog.Service
-- has initialized the DrugCatalog schema. This is safe to rerun: existing IDs are skipped.
IF OBJECT_ID(N'dbo.Drugs', N'U') IS NULL
    THROW 50001, 'Source table dbo.Drugs does not exist.', 1;

IF OBJECT_ID(N'DrugCatalog.Drugs', N'U') IS NULL
    THROW 50002, 'Target table DrugCatalog.Drugs does not exist. Start DrugCatalog.Service first.', 1;

WITH [SourceRecords] AS (
    SELECT source.*,
           ROW_NUMBER() OVER (
               PARTITION BY source.[OpenFdaId]
               ORDER BY source.[UpdatedAt] DESC, source.[Id]
           ) AS [OpenFdaRank]
    FROM [dbo].[Drugs] AS source
)
INSERT INTO [DrugCatalog].[Drugs] (
    [Id], [OpenFdaId], [SetId], [EffectiveTime], [Version], [BrandName], [GenericName],
    [ManufacturerName], [DosageForm], [Route], [ProductNdc], [PackageNdc], [ProductType],
    [SubstanceName], [Rxcui], [SplId], [SplSetId], [IsOriginalPackager], [PharmClassMoa],
    [PharmClassCs], [PharmClassEpc], [Unii], [ActiveIngredient], [Purpose], [IndicationsAndUsage],
    [Warnings], [DoNotUse], [AskDoctor], [AskDoctorOrPharmacist], [WhenUsing], [StopUse],
    [PregnancyOrBreastFeeding], [KeepOutOfReachOfChildren], [DosageAndAdministration],
    [DosageAndAdministrationTable], [InactiveIngredient], [SplProductDataElements],
    [SplUnclassifiedSection], [PackageLabelPrincipalDisplayPanel], [RecentMajorChanges],
    [CreatedAt], [UpdatedAt]
)
SELECT
    source.[Id], source.[OpenFdaId], source.[SetId], source.[EffectiveTime], source.[Version],
    source.[BrandName], source.[GenericName], source.[ManufacturerName], source.[DosageForm],
    source.[Route], source.[ProductNdc], source.[PackageNdc], source.[ProductType],
    source.[SubstanceName], source.[Rxcui], source.[SplId], source.[SplSetId],
    source.[IsOriginalPackager], source.[PharmClassMoa], source.[PharmClassCs],
    source.[PharmClassEpc], source.[Unii], source.[ActiveIngredient], source.[Purpose],
    source.[IndicationsAndUsage], source.[Warnings], source.[DoNotUse], source.[AskDoctor],
    source.[AskDoctorOrPharmacist], source.[WhenUsing], source.[StopUse],
    source.[PregnancyOrBreastFeeding], source.[KeepOutOfReachOfChildren],
    source.[DosageAndAdministration], source.[DosageAndAdministrationTable],
    source.[InactiveIngredient], source.[SplProductDataElements], source.[SplUnclassifiedSection],
    source.[PackageLabelPrincipalDisplayPanel], source.[RecentMajorChanges],
    source.[CreatedAt], source.[UpdatedAt]
FROM [SourceRecords] AS source
WHERE (source.[OpenFdaId] IS NULL OR source.[OpenFdaRank] = 1)
  AND
  (
      source.[OpenFdaId] IS NULL
      OR NOT EXISTS (
          SELECT 1
          FROM [DrugCatalog].[Drugs] AS catalog
          WHERE catalog.[OpenFdaId] = source.[OpenFdaId]
      )
  )
  AND NOT EXISTS (
      SELECT 1
      FROM [DrugCatalog].[Drugs] AS catalog
      WHERE catalog.[Id] = source.[Id]
  );
