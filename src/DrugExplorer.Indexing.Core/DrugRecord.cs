namespace DrugExplorer.Indexing.Core;

// Minimal, self-owned projection of the fields a drug record needs for indexing.
// Intentionally decoupled from the monolith's DrugExplorer.Domain.Entities.Drug.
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
