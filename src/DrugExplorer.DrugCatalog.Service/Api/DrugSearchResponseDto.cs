namespace DrugExplorer.DrugCatalog.Service.Api;

public sealed class DrugSearchResponseDto
{
    public string NormalizedQuery { get; set; } = string.Empty;
    public List<DrugGroupDto> Groups { get; set; } = [];
    public int TotalGroups => Groups.Count;
    public int TotalVariants => Groups.Sum(group => group.TotalVariants);
}

public sealed class DrugGroupDto
{
    public string GroupName { get; set; } = string.Empty;
    public string? GenericName { get; set; }
    public int TotalVariants { get; set; }
    public double Score { get; set; }
    public List<DrugVariantDto> Variants { get; set; } = [];
}

public sealed class DrugVariantDto
{
    public string Name { get; set; } = string.Empty;
    public string? Manufacturer { get; set; }
    public string? DosageForm { get; set; }
    public string? Route { get; set; }
    public string? Purpose { get; set; }
    public string? Warnings { get; set; }
    public string? ActiveIngredient { get; set; }
    public string? DoNotUse { get; set; }
    public string? AskDoctor { get; set; }
    public string? AskDoctorOrPharmacist { get; set; }
    public string? WhenUsing { get; set; }
    public string? StopUse { get; set; }
    public string? PregnancyOrBreastFeeding { get; set; }
    public string? KeepOutOfReachOfChildren { get; set; }
    public string? DosageAndAdministration { get; set; }
    public string? InactiveIngredient { get; set; }
    public string? ProductType { get; set; }
    public string? ApplicationNumber { get; set; }
}

public sealed class DrugsSeedResponseDto
{
    public int TotalInserted { get; set; }
    public int TotalSkippedDuplicates { get; set; }
    public int TotalSkippedByLimit { get; set; }
    public int QueriesUsed { get; set; }
    public int RequestsMade { get; set; }
    public bool ReachedTarget { get; set; }
}
