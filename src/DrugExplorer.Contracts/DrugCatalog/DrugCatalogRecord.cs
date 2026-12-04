namespace DrugExplorer.Contracts.DrugCatalog;

public sealed record DrugCatalogRecord(
    Guid Id,
    string? GenericName,
    string? BrandName,
    string? Purpose,
    string? Warnings,
    string? DoNotUse,
    string? AskDoctor,
    string? AskDoctorOrPharmacist,
    string? PregnancyOrBreastFeeding,
    string? DosageAndAdministration,
    string? ActiveIngredient);

public sealed record DrugCatalogPage(IReadOnlyList<DrugCatalogRecord> Items);
