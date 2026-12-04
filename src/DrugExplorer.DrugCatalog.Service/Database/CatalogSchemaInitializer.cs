using Microsoft.EntityFrameworkCore;

namespace DrugExplorer.DrugCatalog.Service.Database;

public sealed class CatalogSchemaInitializer(DrugCatalogDbContext context)
{
    public async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        const string resourceName = "DrugExplorer.DrugCatalog.Service.Database.catalog-schema.sql";
        await using var stream = typeof(CatalogSchemaInitializer).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded schema resource '{resourceName}' was not found.");
        using var reader = new StreamReader(stream);
        var sql = await reader.ReadToEndAsync(cancellationToken);
        await context.Database.ExecuteSqlRawAsync(sql, cancellationToken);
    }
}
