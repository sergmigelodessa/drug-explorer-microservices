using DrugExplorer.Indexing.Core;
using DrugExplorer.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DrugExplorer.Indexing.Worker;

// Adapts the monolith's shared SQL database to Indexing.Core's IDrugRecordRepository.
// This is the worker's transitional dependency on the monolith's data store (see
// README.md); Indexing.Core itself has no reference to DrugExplorer.Persistence/Domain.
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
