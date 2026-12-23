using DrugExplorer.Domain.Entities;
using DrugExplorer.DrugCatalog.Service.Database;
using DrugExplorer.DrugCatalog.Service.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DrugExplorer.DrugCatalog.Service.Tests;

[TestClass]
public sealed class CatalogDrugRepositoryTests
{
    [TestMethod]
    public void CatalogSchema_IsEmbeddedForStartupInitialization()
    {
        const string resourceName = "DrugExplorer.DrugCatalog.Service.Database.catalog-schema.sql";

        using var stream = typeof(CatalogSchemaInitializer).Assembly.GetManifestResourceStream(resourceName);

        Assert.IsNotNull(stream);
    }

    [TestMethod]
    public async Task InsertAsync_PersistsDrugAndTransactionalIngestionEvent()
    {
        await using var context = CreateContext();
        var repository = new CatalogDrugRepository(context);
        var drug = new Drug
        {
            OpenFdaId = "openfda-1",
            GenericName = "Aspirin",
            BrandName = "Example",
            Purpose = "Pain relief"
        };

        await repository.InsertAsync(drug);

        var stored = await context.Drugs.SingleAsync();
        Assert.AreEqual(drug.Id, stored.Id);
        Assert.AreEqual("Pain relief", stored.Purpose);
        var message = await context.OutboxMessages.SingleAsync();
        Assert.AreEqual("aspirin|example", message.DrugKey);
        Assert.IsNull(message.PublishedAtUtc);
    }

    [TestMethod]
    public async Task AddSearchCandidatesAsync_SkipsAlreadyStoredOpenFdaIds()
    {
        await using var context = CreateContext();
        var repository = new CatalogDrugRepository(context);
        var candidate = new DrugExplorer.Domain.Models.DrugCandidate
        {
            OpenFdaId = "openfda-1",
            GenericName = "Aspirin",
            BrandName = "Example",
            Purpose = "Pain relief"
        };

        Assert.AreEqual(1, await repository.AddSearchCandidatesAsync([candidate], CancellationToken.None));
        Assert.AreEqual(0, await repository.AddSearchCandidatesAsync([candidate], CancellationToken.None));
        Assert.AreEqual(1, await context.Drugs.CountAsync());
        Assert.AreEqual(1, await context.OutboxMessages.CountAsync());
    }

    [TestMethod]
    public async Task GetCatalogPageAsync_ReturnsTheIndexingProjectionInStableOrder()
    {
        await using var context = CreateContext();
        var firstId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var secondId = Guid.Parse("00000000-0000-0000-0000-000000000002");
        context.Drugs.AddRange(
            new DrugExplorer.DrugCatalog.Service.Models.CatalogDrug
            {
                Id = secondId,
                BrandName = "Second",
                Purpose = "Second purpose"
            },
            new DrugExplorer.DrugCatalog.Service.Models.CatalogDrug
            {
                Id = firstId,
                BrandName = "First",
                Purpose = "First purpose"
            });
        await context.SaveChangesAsync();
        var repository = new CatalogDrugRepository(context);

        var page = await repository.GetCatalogPageAsync(0, 1, CancellationToken.None);

        Assert.HasCount(1, page);
        Assert.AreEqual(firstId, page[0].Id);
        Assert.AreEqual("First purpose", page[0].Purpose);
    }

    [TestMethod]
    public async Task GetCatalogDrugsByDrugKeyAsyncMatchesNormalizedGenericAndBrandNames()
    {
        await using var context = CreateContext();
        context.Drugs.AddRange(
            new DrugExplorer.DrugCatalog.Service.Models.CatalogDrug
            {
                Id = Guid.NewGuid(),
                GenericName = " Aspirin ",
                BrandName = "Example",
                Purpose = "Target"
            },
            new DrugExplorer.DrugCatalog.Service.Models.CatalogDrug
            {
                Id = Guid.NewGuid(),
                GenericName = "Aspirin",
                BrandName = "Other",
                Purpose = "Unrelated"
            });
        await context.SaveChangesAsync();
        var repository = new CatalogDrugRepository(context);

        var records = await repository.GetCatalogDrugsByDrugKeyAsync("aspirin|example", CancellationToken.None);

        Assert.HasCount(1, records);
        Assert.AreEqual("Target", records[0].Purpose);
    }

    private static DrugCatalogDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<DrugCatalogDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new DrugCatalogDbContext(options);
    }
}
