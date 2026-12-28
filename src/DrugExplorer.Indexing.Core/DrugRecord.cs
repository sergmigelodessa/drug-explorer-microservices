namespace DrugExplorer.Indexing.Core;

// Minimal projection of the fields a drug record needs for indexing.
public sealed record DrugRecord(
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
