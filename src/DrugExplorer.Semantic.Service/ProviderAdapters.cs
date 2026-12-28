using DrugExplorer.Application.Interfaces;
using DrugExplorer.Domain.Entities;
using DrugExplorer.Domain.Enums;
using DrugExplorer.Domain.Exceptions;
using DrugExplorer.Domain.Models;
using ProviderInterfaces = DrugExplorer.ProviderAbstractions.Interfaces;

namespace DrugExplorer.Semantic.Service;

public sealed class EmbeddingAdapter(ProviderInterfaces.IEmbeddingService provider) : IEmbeddingService
{
    public async Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken = default)
    {
        try
        {
            return await provider.EmbedAsync(text, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new ExternalApiException($"Failed to call Ollama embeddings API: {ex.Message}", ex)
            {
                ApiName = "Ollama",
                HttpStatusCode = 502
            };
        }
        catch (InvalidDataException ex)
        {
            throw new ExternalApiException("Ollama returned an empty embedding", ex)
            {
                ApiName = "Ollama"
            };
        }
    }
}

public sealed class ChatAdapter(ProviderInterfaces.IChatCompletionService provider) : IAIModelClientService
{
    public async Task<string> SendPrompt(string prompt, CancellationToken cancellationToken = default)
    {
        try
        {
            return await provider.CompleteAsync(prompt, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new ExternalApiException($"Failed to call Ollama generate API: {ex.Message}", ex)
            {
                ApiName = "Ollama",
                HttpStatusCode = 502
            };
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ExternalApiException("Ollama generate API request timed out", ex)
            {
                ApiName = "Ollama",
                HttpStatusCode = 504
            };
        }
    }
}

public sealed class VectorStoreAdapter(ProviderInterfaces.IVectorStore provider) : IVectorStore
{
    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await provider.CountAsync(cancellationToken);
        }
        catch (Exception ex) when (IsConnectionFailure(ex, cancellationToken))
        {
            throw CreateConnectionException(ex);
        }
    }

    public async Task<IReadOnlyList<VectorSearchHit>> SearchAsync(
        float[] queryVector,
        int topK,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var hits = await provider.SearchAsync(queryVector, topK, cancellationToken);
            return hits.Select(hit =>
            {
                if (!Enum.TryParse<DrugChunkType>(hit.ChunkType, out var chunkType)
                    || !Enum.IsDefined(chunkType))
                {
                    throw new InvalidDataException($"Invalid chunk type '{hit.ChunkType}' for point '{hit.Id}'.");
                }

                return new VectorSearchHit(new DrugEmbedding
                {
                    Id = hit.Id,
                    DrugKey = hit.DrugKey,
                    BrandName = hit.BrandName,
                    GenericName = hit.GenericName,
                    ChunkType = chunkType,
                    ChunkText = hit.ChunkText
                }, hit.Similarity);
            }).ToArray();
        }
        catch (Exception ex) when (IsConnectionFailure(ex, cancellationToken))
        {
            throw CreateConnectionException(ex);
        }
    }

    private static bool IsConnectionFailure(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException { StatusCode: null }
        || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested);

    private static ExternalApiException CreateConnectionException(Exception exception) =>
        new($"Failed to call Qdrant: {exception.Message}", exception)
        {
            ApiName = "Qdrant",
            HttpStatusCode = 502
        };
}
