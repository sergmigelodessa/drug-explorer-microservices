using DrugExplorer.Domain.Models;

namespace DrugExplorer.DrugCatalog.Service.Api;

public sealed class DrugResultMapper
{
    public DrugSearchResponseDto MapSearchResult(DrugSearchResult result) => new()
    {
        NormalizedQuery = result.NormalizedQuery,
        Groups = result.Groups.Select(group => new DrugGroupDto
        {
            GroupName = group.GroupName,
            GenericName = group.GenericName,
            TotalVariants = group.TotalVariants,
            Score = group.Score,
            Variants = group.Variants.Select(variant => new DrugVariantDto
            {
                Name = variant.Name,
                Manufacturer = variant.Manufacturer,
                DosageForm = variant.DosageForm,
                Route = variant.Route,
                Purpose = variant.Purpose,
                Warnings = variant.Warnings,
                ActiveIngredient = variant.ActiveIngredient,
                DoNotUse = variant.DoNotUse,
                AskDoctor = variant.AskDoctor,
                AskDoctorOrPharmacist = variant.AskDoctorOrPharmacist,
                WhenUsing = variant.WhenUsing,
                StopUse = variant.StopUse,
                PregnancyOrBreastFeeding = variant.PregnancyOrBreastFeeding,
                KeepOutOfReachOfChildren = variant.KeepOutOfReachOfChildren,
                DosageAndAdministration = variant.DosageAndAdministration,
                InactiveIngredient = variant.InactiveIngredient,
                ProductType = variant.ProductType,
                ApplicationNumber = variant.ApplicationNumber
            }).ToList()
        }).ToList()
    };
}
