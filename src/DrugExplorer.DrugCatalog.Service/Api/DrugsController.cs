using DrugExplorer.Application.Interfaces;
using DrugExplorer.DrugCatalog.Service.Search;
using Microsoft.AspNetCore.Mvc;

namespace DrugExplorer.DrugCatalog.Service.Api;

[ApiController]
[Route("api/drugs")]
public sealed class DrugsController(
    CatalogSearchService searchService,
    IMedicamentSeedService seedService,
    DrugResultMapper mapper,
    ILogger<DrugsController> logger) : ControllerBase
{
    [HttpGet("search")]
    [ProducesResponseType<DrugSearchResponseDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DrugSearchResponseDto>> Search([FromQuery] string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("Query parameter is required and cannot be empty", nameof(query));
        if (query.Length < 2)
            throw new ArgumentException("Query must be at least 2 characters long", nameof(query));
        if (query.Length > 256)
            throw new ArgumentException("Query cannot exceed 256 characters", nameof(query));

        var result = await searchService.SearchAsync(query);
        return Ok(mapper.MapSearchResult(result));
    }

    [HttpPost("seed-medicaments")]
    [ProducesResponseType<DrugsSeedResponseDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DrugsSeedResponseDto>> SeedMedicaments(
        [FromQuery] int targetCount = 1000,
        CancellationToken cancellationToken = default)
    {
        if (targetCount < 1 || targetCount > 5000)
            throw new ArgumentException("targetCount must be between 1 and 5000", nameof(targetCount));

        logger.LogInformation("Medicament seeding requested. Target count: {TargetCount}", targetCount);
        var result = await seedService.SeedAsync(targetCount, cancellationToken);
        var response = new DrugsSeedResponseDto
        {
            TotalInserted = result.TotalInserted,
            TotalSkippedDuplicates = result.TotalSkippedDuplicates,
            TotalSkippedByLimit = result.TotalSkippedByLimit,
            QueriesUsed = result.QueriesUsed,
            RequestsMade = result.RequestsMade,
            ReachedTarget = result.ReachedTarget
        };
        logger.LogInformation("Medicament seeding completed. Inserted: {Inserted}", response.TotalInserted);
        return Ok(response);
    }
}
