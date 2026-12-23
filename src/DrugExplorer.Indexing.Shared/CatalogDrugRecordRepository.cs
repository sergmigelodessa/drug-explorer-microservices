using System.Net.Http.Json;
using DrugExplorer.Contracts.DrugCatalog;
using DrugExplorer.Indexing.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DrugExplorer.Indexing.Shared;

public sealed class CatalogDrugRecordRepository(HttpClient httpClient) : IDrugRecordRepository
{
    public async Task<IReadOnlyList<DrugRecord>> GetPageAsync(
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        var page = await httpClient.GetFromJsonAsync<DrugCatalogPage>(
            $"internal/drugs?skip={skip}&take={take}",
            cancellationToken)
            ?? throw new InvalidOperationException("The Drug Catalog returned an empty page response.");

        return page.Items.Select(ToDrugRecord).ToList();
    }

    public async Task<IReadOnlyList<DrugRecord>> GetByDrugKeyAsync(
        string drugKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(drugKey);
        var page = await httpClient.GetFromJsonAsync<DrugCatalogPage>(
            $"internal/drugs/by-key?drugKey={Uri.EscapeDataString(drugKey)}",
            cancellationToken)
            ?? throw new InvalidOperationException("The Drug Catalog returned an empty drug-key response.");

        return page.Items.Select(ToDrugRecord).ToList();
    }

    private static DrugRecord ToDrugRecord(DrugCatalogRecord item) => new(
        item.Id,
        item.GenericName,
        item.BrandName,
        item.Purpose,
        item.Warnings,
        item.DoNotUse,
        item.AskDoctor,
        item.AskDoctorOrPharmacist,
        item.PregnancyOrBreastFeeding,
        item.DosageAndAdministration,
        item.ActiveIngredient);
}

public static class DrugCatalogClientRegistration
{
    public static IServiceCollection AddDrugCatalogRecordRepository(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var configuredBaseUrl = configuration["DrugCatalog:BaseUrl"];
        if (string.IsNullOrWhiteSpace(configuredBaseUrl)
            || !Uri.TryCreate(configuredBaseUrl, UriKind.Absolute, out var baseAddress)
            || baseAddress.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException("DrugCatalog:BaseUrl must be an absolute HTTP or HTTPS URL.");
        }

        if (!baseAddress.AbsoluteUri.EndsWith("/", StringComparison.Ordinal))
        {
            baseAddress = new Uri(baseAddress.AbsoluteUri + "/", UriKind.Absolute);
        }

        var apiKey = configuration["DrugCatalog:InternalApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("DrugCatalog:InternalApiKey is required.");
        }

        services.AddHttpClient<IDrugRecordRepository, CatalogDrugRecordRepository>(client =>
        {
            client.BaseAddress = baseAddress;
            client.DefaultRequestHeaders.Add("X-DrugCatalog-Api-Key", apiKey);
        });
        return services;
    }
}
