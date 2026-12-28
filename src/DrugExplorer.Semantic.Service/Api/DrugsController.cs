using DrugExplorer.Application.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace DrugExplorer.Semantic.Service.Api;

[ApiController]
[Route("api/drugs")]
public sealed class DrugsController(
    ISemanticSearchService semanticSearch,
    IRagCustomQuestionService rag) : ControllerBase
{
    [HttpGet("semantic-search")]
    public async Task<ActionResult<SemanticSearchResponseDto>> SemanticSearch(
        [FromQuery] string query,
        [FromQuery] int topK = 10)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("Query parameter is required and cannot be empty", nameof(query));
        if (query.Length < 2)
            throw new ArgumentException("Query must be at least 2 characters long", nameof(query));
        if (topK < 1 || topK > 50)
            throw new ArgumentException("topK must be between 1 and 50", nameof(topK));

        var results = await semanticSearch.SearchAsync(query, topK, HttpContext.RequestAborted);
        return Ok(new SemanticSearchResponseDto
        {
            Query = query,
            Results = results.Select(result => new SemanticDrugResultDto
            {
                BrandName = result.BrandName,
                GenericName = result.GenericName,
                ChunkType = result.ChunkType.ToString(),
                MatchedText = result.MatchedText,
                Score = Math.Round(result.Score, 4)
            }).ToList()
        });
    }

    [HttpPost("custom-question")]
    public async Task<ActionResult<CustomQuestionResponseDto>> CustomQuestion(
        [FromBody] CustomQuestionRequestDto request)
    {
        if (string.IsNullOrWhiteSpace(request.Question))
            throw new ArgumentException("Question is required and cannot be empty", nameof(request));
        if (request.Question.Length < 3)
            throw new ArgumentException("Question must be at least 3 characters long", nameof(request));
        if (request.Question.Length > 512)
            throw new ArgumentException("Question cannot exceed 512 characters", nameof(request));

        var answer = await rag.DoRequestAsync(request.Question, HttpContext.RequestAborted);
        return Ok(new CustomQuestionResponseDto
        {
            Answer = answer.Answer,
            Grounded = answer.Grounded,
            Sources = answer.Sources.Select(source => new RagSourceDto
            {
                BrandName = source.BrandName,
                GenericName = source.GenericName,
                ChunkType = source.ChunkType,
                ChunkText = source.ChunkText,
                Similarity = Math.Round(source.Similarity, 4)
            }).ToList()
        });
    }
}
