namespace DrugExplorer.Indexing.Core;

// Mirrors DrugExplorer.Domain.Enums.DrugChunkType from the monolith. Kept as an
// independent copy so Indexing.Core does not reference the monolith.
public enum DrugChunkType
{
    Purpose,
    Warnings,
    DoNotUse,
    AskDoctor,
    AskDoctorOrPharmacist,
    PregnancyOrBreastFeeding,
    DosageAndAdministration,
    ActiveIngredient
}
