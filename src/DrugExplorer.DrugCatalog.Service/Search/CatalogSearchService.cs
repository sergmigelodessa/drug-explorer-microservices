using DrugExplorer.Application.Interfaces;
using DrugExplorer.Domain.Models;
using Microsoft.Extensions.Caching.Memory;

namespace DrugExplorer.DrugCatalog.Service.Search;

public sealed class CatalogSearchService(
    IDrugNormalizationService normalizer,
    IOpenFdaClient openFdaClient,
    IDrugGroupingService groupingService,
    IMemoryCache cache,
    IConfiguration configuration,
    ILogger<CatalogSearchService> logger,
    IServiceScopeFactory scopeFactory)
{
    private const string CacheKeyPrefix = "drug_search_";
    private const int DefaultCacheTtlMinutes = 10;

    public async Task<DrugSearchResult> SearchAsync(string query)
    {
        try
        {
            var normalized = normalizer.Normalize(query);
            var cacheKey = $"{CacheKeyPrefix}{normalized.GetHashCode():X}";
            var isCachingEnabled = GetCachingEnabled();

            if (isCachingEnabled && cache.TryGetValue<DrugSearchResult>(cacheKey, out var cachedResult))
            {
                logger.LogInformation("Cache hit for normalized query: {NormalizedQuery}", normalized);
                return cachedResult!;
            }

            logger.LogInformation("Cache miss for normalized query: {NormalizedQuery}. Fetching from API...", normalized);
            var candidates = await openFdaClient.SearchAsync(normalized);
            IngestCatalogRecordsInBackground(candidates);

            var result = new DrugSearchResult
            {
                NormalizedQuery = normalized,
                Groups = groupingService.Group(candidates)
            };

            if (isCachingEnabled)
            {
                var ttlMinutes = GetCacheTtlMinutes();
                cache.Set(
                    cacheKey,
                    result,
                    new MemoryCacheEntryOptions().SetAbsoluteExpiration(TimeSpan.FromMinutes(ttlMinutes)));
                logger.LogInformation(
                    "Search result cached for {CacheTtlMinutes} minutes. Cache key: {CacheKey}",
                    ttlMinutes,
                    cacheKey);
            }

            return result;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error during drug search for query: {Query}", query);
            throw;
        }
    }

    private void IngestCatalogRecordsInBackground(IReadOnlyList<DrugCandidate> candidates)
    {
        if (candidates.Count == 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var ingestion = scope.ServiceProvider.GetRequiredService<ICatalogSearchIngestionService>();
                await ingestion.IngestAsync(candidates, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Background OpenFDA catalog ingestion failed");
            }
        });
    }

    private bool GetCachingEnabled() =>
        bool.TryParse(configuration["CacheSettings:EnableCaching"], out var enabled) ? enabled : true;

    private int GetCacheTtlMinutes() =>
        int.TryParse(configuration["CacheSettings:SearchCacheTtlMinutes"], out var ttl)
            ? ttl
            : DefaultCacheTtlMinutes;
}
