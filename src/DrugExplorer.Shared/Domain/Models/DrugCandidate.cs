namespace DrugExplorer.Domain.Models;

public class DrugCandidate
{
    public string? OpenFdaId { get; init; }

    public string? SetId { get; init; }

    public string? EffectiveTime { get; init; }

    public string? Version { get; init; }

    public string BrandName { get; init; } = string.Empty;

    public string GenericName { get; init; } = string.Empty;

    public string Manufacturer { get; init; } = string.Empty;

    public string? DosageForm { get; init; }

    public string? Route { get; init; }

    public string? ProductNdc { get; init; }

    public string? PackageNdc { get; init; }

    public string? SubstanceName { get; init; }

    public string? Rxcui { get; init; }

    public string? SplId { get; init; }

    public string? SplSetId { get; init; }

    public bool? IsOriginalPackager { get; init; }

    public string? PharmClassMoa { get; init; }

    public string? PharmClassCs { get; init; }

    public string? PharmClassEpc { get; init; }

    public string? Unii { get; init; }

    public string? Purpose { get; init; }

    public string? IndicationsAndUsage { get; init; }

    public string? Warnings { get; init; }

    public string? ActiveIngredient { get; init; }

    public string? DoNotUse { get; init; }

    public string? AskDoctor { get; init; }

    public string? AskDoctorOrPharmacist { get; init; }

    public string? WhenUsing { get; init; }

    public string? StopUse { get; init; }

    public string? PregnancyOrBreastFeeding { get; init; }

    public string? KeepOutOfReachOfChildren { get; init; }

    public string? DosageAndAdministration { get; init; }

    public string? DosageAndAdministrationTable { get; init; }

    public string? InactiveIngredient { get; init; }

    public string? SplProductDataElements { get; init; }

    public string? SplUnclassifiedSection { get; init; }

    public string? PackageLabelPrincipalDisplayPanel { get; init; }

    public string? RecentMajorChanges { get; init; }

    public string? ProductType { get; init; }

    public string? ApplicationNumber { get; init; }
}
