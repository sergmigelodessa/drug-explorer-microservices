namespace DrugExplorer.Indexing.Core;

// Stable section names used when producing deterministic vector point IDs.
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
