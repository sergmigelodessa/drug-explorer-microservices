using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using DrugExplorer.ProviderAbstractions.Interfaces;
using DrugExplorer.ProviderAbstractions.Models;

namespace DrugExplorer.Providers.Qdrant;

public sealed class QdrantVectorIndexInspector : IVectorIndexInspector
{
    private const int PageSize = 100;

    // Plain JSON has no NaN/Infinity literals, but some producers emit them anyway;
    // accept them here so a genuinely malformed stored vector is still detected
    // instead of failing deserialization outright.
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    private readonly HttpClient _httpClient;
    private readonly string _collectionPath;

    public QdrantVectorIndexInspector(HttpClient httpClient, QdrantOptions options)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.CollectionName);

        _httpClient = httpClient;
        _collectionPath = $"collections/{Uri.EscapeDataString(options.CollectionName)}";
    }

    public async Task<VectorIndexHealthReport> InspectAsync(
        int expectedDimension,
        int sampleSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedDimension);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleSize);

        var scanned = 0;
        var malformed = 0;
        var mismatched = 0;
        var dimensions = new HashSet<int>();
        JsonElement? offset = null;

        while (scanned < sampleSize)
        {
            var limit = Math.Min(PageSize, sampleSize - scanned);
            using var response = await _httpClient.PostAsJsonAsync(
                $"{_collectionPath}/points/scroll",
                new ScrollRequest(limit, true, false, offset),
                cancellationToken);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                break;
            }

            response.EnsureSuccessStatusCode();

            var result = await response.Content.ReadFromJsonAsync<ScrollResponse>(
                ReadOptions, cancellationToken);
            var points = result?.Result?.Points
                ?? throw new InvalidDataException("Qdrant returned no scroll results collection.");

            if (points.Count == 0)
            {
                break;
            }

            foreach (var point in points)
            {
                scanned++;
                var vector = point.Vector ?? [];
                dimensions.Add(vector.Length);

                if (vector.Length == 0 || vector.Any(component => float.IsNaN(component) || float.IsInfinity(component))
                    || vector.All(component => component == 0f))
                {
                    malformed++;
                }
                else if (vector.Length != expectedDimension)
                {
                    mismatched++;
                }
            }

            offset = result.Result.NextPageOffset;
            if (offset is null || offset.Value.ValueKind == JsonValueKind.Null)
            {
                break;
            }
        }

        return new VectorIndexHealthReport(scanned, malformed, mismatched, dimensions);
    }

    private sealed record ScrollRequest(
        [property: JsonPropertyName("limit")] int Limit,
        [property: JsonPropertyName("with_vector")] bool WithVector,
        [property: JsonPropertyName("with_payload")] bool WithPayload,
        [property: JsonPropertyName("offset")] JsonElement? Offset);

    private sealed class ScrollResponse
    {
        [JsonPropertyName("result")]
        public ScrollResult? Result { get; init; }
    }

    private sealed class ScrollResult
    {
        [JsonPropertyName("points")]
        public List<ScrollPoint>? Points { get; init; }

        [JsonPropertyName("next_page_offset")]
        public JsonElement? NextPageOffset { get; init; }
    }

    private sealed class ScrollPoint
    {
        [JsonPropertyName("vector")]
        public float[]? Vector { get; init; }
    }
}
