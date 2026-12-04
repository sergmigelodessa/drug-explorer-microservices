using System.Text.Json;
using DrugExplorer.Indexing.Core;
using DrugExplorer.Indexing.Shared;
using DrugExplorer.ProviderAbstractions.Interfaces;
using DrugExplorer.Providers.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddDrugCatalogRecordRepository(builder.Configuration);
builder.Services.AddScoped<IVerificationReportBuilder, VerificationReportBuilder>();
builder.Services.AddDrugExplorerProviders(builder.Configuration);

using var host = builder.Build();
using var scope = host.Services.CreateScope();
var reportBuilder = scope.ServiceProvider.GetRequiredService<IVerificationReportBuilder>();
var report = await reportBuilder.BuildAsync(cancellationToken: CancellationToken.None);

if (args.Contains("--json", StringComparer.OrdinalIgnoreCase))
{
    Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
}
else
{
    PrintReport(report);
}

Environment.ExitCode = report.IsHealthy ? 0 : 1;
return;

static void PrintReport(VerificationReport report)
{
    Console.WriteLine("=== DrugExplorer Catalog vs Qdrant verification report ===");
    Console.WriteLine($"Generated at (UTC): {report.GeneratedAtUtc:O}");
    Console.WriteLine();

    Console.WriteLine("-- Counts --");
    Console.WriteLine($"Drugs scanned (Catalog):        {report.SqlDrugsScanned}");
    Console.WriteLine($"Expected chunk count (Catalog): {report.SqlExpectedChunkCount}");
    Console.WriteLine($"Qdrant point count:            {report.QdrantPointCount}");
    Console.WriteLine($"Counts match:                  {(report.SqlExpectedChunkCount == report.QdrantPointCount ? "yes" : "NO")}");
    Console.WriteLine();

    Console.WriteLine("-- Vector health sample --");
    Console.WriteLine($"Points scanned:                {report.QdrantPointsScanned}");
    Console.WriteLine($"Malformed embeddings:          {report.QdrantMalformedEmbeddings}");
    Console.WriteLine($"Dimension mismatches:          {report.QdrantDimensionMismatches}");
    Console.WriteLine($"Distinct dimensions observed:  {string.Join(", ", report.QdrantDistinctDimensions.OrderBy(d => d))}");
    Console.WriteLine();

    Console.WriteLine("-- Sample similarity queries --");
    foreach (var sample in report.SimilaritySamples)
    {
        Console.WriteLine($"Query: \"{sample.Query}\"");
        if (sample.Hits.Count == 0)
        {
            Console.WriteLine("  (no hits)");
        }

        foreach (var hit in sample.Hits)
        {
            Console.WriteLine(
                $"  [{hit.Similarity:F4}] {hit.ChunkType} - {hit.BrandName} / {hit.GenericName}: {Truncate(hit.ChunkText, 80)}");
        }

        Console.WriteLine();
    }

    Console.WriteLine(report.IsHealthy ? "Result: HEALTHY" : "Result: ISSUES FOUND");
}

static string Truncate(string text, int maxLength) =>
    text.Length <= maxLength ? text : string.Concat(text.AsSpan(0, maxLength), "...");
