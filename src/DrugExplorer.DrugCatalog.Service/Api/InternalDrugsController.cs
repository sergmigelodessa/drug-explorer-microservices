using DrugExplorer.Contracts.DrugCatalog;
using DrugExplorer.DrugCatalog.Service.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace DrugExplorer.DrugCatalog.Service.Api;

[ApiController]
[Route("internal/drugs")]
public sealed class InternalDrugsController(ICatalogDrugRepository repository) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<DrugCatalogPage>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DrugCatalogPage>> GetPage(
        [FromQuery] int skip = 0,
        [FromQuery] int take = 100,
        CancellationToken cancellationToken = default)
    {
        if (skip < 0)
            throw new ArgumentException("skip cannot be negative", nameof(skip));
        if (take < 1 || take > 1000)
            throw new ArgumentException("take must be between 1 and 1000", nameof(take));

        var items = await repository.GetCatalogPageAsync(skip, take, cancellationToken);
        return Ok(new DrugCatalogPage(items));
    }

    [HttpGet("by-key")]
    [ProducesResponseType<DrugCatalogPage>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DrugCatalogPage>> GetByDrugKey(
        [FromQuery] string drugKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(drugKey);
        var items = await repository.GetCatalogDrugsByDrugKeyAsync(drugKey, cancellationToken);
        return Ok(new DrugCatalogPage(items));
    }
}
