namespace DrugExplorer.Semantic.Service.Api;

public sealed class SemanticSearchResponseDto
{
    public string Query { get; set; } = string.Empty;
    public List<SemanticDrugResultDto> Results { get; set; } = [];
}

public sealed class SemanticDrugResultDto
{
    public string BrandName { get; set; } = string.Empty;
    public string GenericName { get; set; } = string.Empty;
    public string ChunkType { get; set; } = string.Empty;
    public string MatchedText { get; set; } = string.Empty;
    public double Score { get; set; }
}

public sealed class CustomQuestionRequestDto
{
    public string Question { get; set; } = string.Empty;
}

public sealed class CustomQuestionResponseDto
{
    public string Answer { get; set; } = string.Empty;
    public bool Grounded { get; set; }
    public List<RagSourceDto> Sources { get; set; } = [];
}

public sealed class RagSourceDto
{
    public string BrandName { get; set; } = string.Empty;
    public string GenericName { get; set; } = string.Empty;
    public string ChunkType { get; set; } = string.Empty;
    public string ChunkText { get; set; } = string.Empty;
    public double Similarity { get; set; }
}
