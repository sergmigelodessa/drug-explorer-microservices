using DrugExplorer.Application.Interfaces;
using DrugExplorer.Application.Services;
using DrugExplorer.Contracts.DrugCatalog;
using DrugExplorer.Domain.Entities;
using DrugExplorer.Domain.Models;
using DrugExplorer.DrugCatalog.Service.Database;
using DrugExplorer.DrugCatalog.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace DrugExplorer.DrugCatalog.Service.Persistence;

public sealed class CatalogDrugRepository(DrugCatalogDbContext context) :
    IMedicamentRepository,
    ICatalogDrugRepository,
    IDrugIngestedOutbox
{
    public async Task<Drug> InsertAsync(Drug drug, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(drug);
        await AddRangeAsync([drug], cancellationToken);
        return drug;
    }

    public async Task<Drug?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var catalogDrug = await context.Drugs.AsNoTracking()
            .FirstOrDefaultAsync(drug => drug.Id == id, cancellationToken);
        return catalogDrug is null ? null : ToDomainDrug(catalogDrug);
    }

    public async Task<HashSet<string>> GetExistingOpenFdaIdsAsync(CancellationToken cancellationToken = default)
    {
        var ids = await context.Drugs.AsNoTracking()
            .Where(drug => drug.OpenFdaId != null)
            .Select(drug => drug.OpenFdaId!)
            .ToListAsync(cancellationToken);
        return new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<Dictionary<string, int>> GetGenericNameCountsAsync(CancellationToken cancellationToken = default)
    {
        return await context.Drugs.AsNoTracking()
            .Where(drug => drug.GenericName != null && drug.GenericName != "")
            .GroupBy(drug => drug.GenericName!.Trim().ToUpper())
            .Select(group => new { GenericName = group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.GenericName, item => item.Count, cancellationToken);
    }

    public async Task<List<Drug>> GetPageAsync(int skip, int take, CancellationToken cancellationToken = default)
    {
        var page = await context.Drugs.AsNoTracking()
            .OrderBy(drug => drug.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(cancellationToken);
        return page.Select(ToDomainDrug).ToList();
    }

    public async Task<int> AddRangeAsync(IEnumerable<Drug> drugs, CancellationToken cancellationToken = default)
    {
        var source = drugs.ToList();
        if (source.Count == 0)
        {
            return 0;
        }

        var catalogDrugs = source.Select(FromDomainDrug).ToList();
        context.Drugs.AddRange(catalogDrugs);
        foreach (var drug in catalogDrugs)
        {
            var drugKey = DrugChunks.BuildDrugKey(drug.GenericName, drug.BrandName);
            if (drugKey.Length == 0)
            {
                continue;
            }

            context.OutboxMessages.Add(new CatalogOutboxMessage
            {
                DrugKey = drugKey
            });
        }

        await context.SaveChangesAsync(cancellationToken);
        return source.Count;
    }

    public async Task<int> AddSearchCandidatesAsync(
        IReadOnlyList<DrugCandidate> candidates,
        CancellationToken cancellationToken)
    {
        var existingIds = await GetExistingOpenFdaIdsAsync(cancellationToken);
        var seenIds = new HashSet<string>(existingIds, StringComparer.OrdinalIgnoreCase);
        var drugs = candidates
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate.OpenFdaId) && seenIds.Add(candidate.OpenFdaId))
            .Select(ToDomainDrug)
            .ToList();
        return await AddRangeAsync(drugs, cancellationToken);
    }

    public async Task<IReadOnlyList<DrugCatalogRecord>> GetCatalogPageAsync(
        int skip,
        int take,
        CancellationToken cancellationToken)
    {
        return await context.Drugs.AsNoTracking()
            .OrderBy(drug => drug.Id)
            .Skip(skip)
            .Take(take)
            .Select(drug => new DrugCatalogRecord(
                drug.Id,
                drug.GenericName,
                drug.BrandName,
                drug.Purpose,
                drug.Warnings,
                drug.DoNotUse,
                drug.AskDoctor,
                drug.AskDoctorOrPharmacist,
                drug.PregnancyOrBreastFeeding,
                drug.DosageAndAdministration,
                drug.ActiveIngredient))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DrugCatalogRecord>> GetCatalogDrugsByDrugKeyAsync(
        string drugKey,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(drugKey);
        return await context.Drugs.AsNoTracking()
            .Where(drug =>
                ((drug.GenericName ?? string.Empty).Trim().ToLower() + "|" +
                 (drug.BrandName ?? string.Empty).Trim().ToLower()) == drugKey)
            .OrderBy(drug => drug.Id)
            .Select(drug => new DrugCatalogRecord(
                drug.Id,
                drug.GenericName,
                drug.BrandName,
                drug.Purpose,
                drug.Warnings,
                drug.DoNotUse,
                drug.AskDoctor,
                drug.AskDoctorOrPharmacist,
                drug.PregnancyOrBreastFeeding,
                drug.DosageAndAdministration,
                drug.ActiveIngredient))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DrugIngestedOutboxItem>> GetUnpublishedAsync(
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        return await context.OutboxMessages.AsNoTracking()
            .Where(message => message.PublishedAtUtc == null)
            .OrderBy(message => message.OccurredAtUtc)
            .Take(batchSize)
            .Select(message => new DrugIngestedOutboxItem(
                message.Id,
                message.CorrelationId,
                message.DrugKey,
                message.OccurredAtUtc))
            .ToListAsync(cancellationToken);
    }

    public async Task MarkPublishedAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var updated = await context.OutboxMessages
            .Where(message => message.Id == id && message.PublishedAtUtc == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(message => message.PublishedAtUtc, DateTimeOffset.UtcNow),
                cancellationToken);
        if (updated != 1)
        {
            throw new InvalidOperationException($"DrugIngested outbox message {id} is missing or already published.");
        }
    }

    private static Drug ToDomainDrug(DrugCandidate candidate) => new()
    {
        OpenFdaId = candidate.OpenFdaId,
        SetId = candidate.SetId,
        EffectiveTime = candidate.EffectiveTime,
        Version = candidate.Version,
        BrandName = candidate.BrandName,
        GenericName = candidate.GenericName,
        ManufacturerName = candidate.Manufacturer,
        DosageForm = candidate.DosageForm,
        Route = candidate.Route,
        ProductNdc = candidate.ProductNdc,
        PackageNdc = candidate.PackageNdc,
        ProductType = candidate.ProductType,
        SubstanceName = candidate.SubstanceName,
        Rxcui = candidate.Rxcui,
        SplId = candidate.SplId,
        SplSetId = candidate.SplSetId,
        IsOriginalPackager = candidate.IsOriginalPackager,
        PharmClassMoa = candidate.PharmClassMoa,
        PharmClassCs = candidate.PharmClassCs,
        PharmClassEpc = candidate.PharmClassEpc,
        Unii = candidate.Unii,
        ActiveIngredient = candidate.ActiveIngredient,
        Purpose = candidate.Purpose,
        IndicationsAndUsage = candidate.IndicationsAndUsage,
        Warnings = candidate.Warnings,
        DoNotUse = candidate.DoNotUse,
        AskDoctor = candidate.AskDoctor,
        AskDoctorOrPharmacist = candidate.AskDoctorOrPharmacist,
        WhenUsing = candidate.WhenUsing,
        StopUse = candidate.StopUse,
        PregnancyOrBreastFeeding = candidate.PregnancyOrBreastFeeding,
        KeepOutOfReachOfChildren = candidate.KeepOutOfReachOfChildren,
        DosageAndAdministration = candidate.DosageAndAdministration,
        DosageAndAdministrationTable = candidate.DosageAndAdministrationTable,
        InactiveIngredient = candidate.InactiveIngredient,
        SplProductDataElements = candidate.SplProductDataElements,
        SplUnclassifiedSection = candidate.SplUnclassifiedSection,
        PackageLabelPrincipalDisplayPanel = candidate.PackageLabelPrincipalDisplayPanel,
        RecentMajorChanges = candidate.RecentMajorChanges
    };

    private static CatalogDrug FromDomainDrug(Drug drug) => new()
    {
        Id = drug.Id,
        OpenFdaId = drug.OpenFdaId,
        SetId = drug.SetId,
        EffectiveTime = drug.EffectiveTime,
        Version = drug.Version,
        BrandName = drug.BrandName,
        GenericName = drug.GenericName,
        ManufacturerName = drug.ManufacturerName,
        DosageForm = drug.DosageForm,
        Route = drug.Route,
        ProductNdc = drug.ProductNdc,
        PackageNdc = drug.PackageNdc,
        ProductType = drug.ProductType,
        SubstanceName = drug.SubstanceName,
        Rxcui = drug.Rxcui,
        SplId = drug.SplId,
        SplSetId = drug.SplSetId,
        IsOriginalPackager = drug.IsOriginalPackager,
        PharmClassMoa = drug.PharmClassMoa,
        PharmClassCs = drug.PharmClassCs,
        PharmClassEpc = drug.PharmClassEpc,
        Unii = drug.Unii,
        ActiveIngredient = drug.ActiveIngredient,
        Purpose = drug.Purpose,
        IndicationsAndUsage = drug.IndicationsAndUsage,
        Warnings = drug.Warnings,
        DoNotUse = drug.DoNotUse,
        AskDoctor = drug.AskDoctor,
        AskDoctorOrPharmacist = drug.AskDoctorOrPharmacist,
        WhenUsing = drug.WhenUsing,
        StopUse = drug.StopUse,
        PregnancyOrBreastFeeding = drug.PregnancyOrBreastFeeding,
        KeepOutOfReachOfChildren = drug.KeepOutOfReachOfChildren,
        DosageAndAdministration = drug.DosageAndAdministration,
        DosageAndAdministrationTable = drug.DosageAndAdministrationTable,
        InactiveIngredient = drug.InactiveIngredient,
        SplProductDataElements = drug.SplProductDataElements,
        SplUnclassifiedSection = drug.SplUnclassifiedSection,
        PackageLabelPrincipalDisplayPanel = drug.PackageLabelPrincipalDisplayPanel,
        RecentMajorChanges = drug.RecentMajorChanges,
        CreatedAt = drug.CreatedAt,
        UpdatedAt = drug.UpdatedAt
    };

    private static Drug ToDomainDrug(CatalogDrug drug) => new()
    {
        Id = drug.Id,
        OpenFdaId = drug.OpenFdaId,
        SetId = drug.SetId,
        EffectiveTime = drug.EffectiveTime,
        Version = drug.Version,
        BrandName = drug.BrandName,
        GenericName = drug.GenericName,
        ManufacturerName = drug.ManufacturerName,
        DosageForm = drug.DosageForm,
        Route = drug.Route,
        ProductNdc = drug.ProductNdc,
        PackageNdc = drug.PackageNdc,
        ProductType = drug.ProductType,
        SubstanceName = drug.SubstanceName,
        Rxcui = drug.Rxcui,
        SplId = drug.SplId,
        SplSetId = drug.SplSetId,
        IsOriginalPackager = drug.IsOriginalPackager,
        PharmClassMoa = drug.PharmClassMoa,
        PharmClassCs = drug.PharmClassCs,
        PharmClassEpc = drug.PharmClassEpc,
        Unii = drug.Unii,
        ActiveIngredient = drug.ActiveIngredient,
        Purpose = drug.Purpose,
        IndicationsAndUsage = drug.IndicationsAndUsage,
        Warnings = drug.Warnings,
        DoNotUse = drug.DoNotUse,
        AskDoctor = drug.AskDoctor,
        AskDoctorOrPharmacist = drug.AskDoctorOrPharmacist,
        WhenUsing = drug.WhenUsing,
        StopUse = drug.StopUse,
        PregnancyOrBreastFeeding = drug.PregnancyOrBreastFeeding,
        KeepOutOfReachOfChildren = drug.KeepOutOfReachOfChildren,
        DosageAndAdministration = drug.DosageAndAdministration,
        DosageAndAdministrationTable = drug.DosageAndAdministrationTable,
        InactiveIngredient = drug.InactiveIngredient,
        SplProductDataElements = drug.SplProductDataElements,
        SplUnclassifiedSection = drug.SplUnclassifiedSection,
        PackageLabelPrincipalDisplayPanel = drug.PackageLabelPrincipalDisplayPanel,
        RecentMajorChanges = drug.RecentMajorChanges,
        CreatedAt = drug.CreatedAt,
        UpdatedAt = drug.UpdatedAt
    };
}
