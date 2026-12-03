using DrugExplorer.Indexing.Core;
using DrugExplorer.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DrugExplorer.Indexing.VerificationReport;

// Adapts the monolith's shared SQL database to Indexing.Core's IDrugRecordRepository.
// Deliberate copy of DrugExplorer.Indexing.Worker's repository of the same name (see
// that project's README note on the transitional dependency on the monolith's store);
// kept in sync by hand since this tool does not reference the worker project.
public sealed class DrugRecordRepository(DrugExplorerDbContext context) : IDrugRecordRepository
{
    public async Task<IReadOnlyList<DrugRecord>> GetPageAsync(int skip, int take, CancellationToken cancellationToken = default)
    {
        return await context.Drugs
            .AsNoTracking()
            .OrderBy(drug => drug.Id)
            .Skip(skip)
            .Take(take)
            .Select(drug => new DrugRecord(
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
}
