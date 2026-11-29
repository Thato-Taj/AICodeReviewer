namespace CodeReviewer.Api.Models;

/// <summary>Machine-parseable result of a review.</summary>
public sealed class CodeReviewResponse
{
    public Guid ReviewId { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public string Model { get; init; } = string.Empty;

    public string Summary { get; init; } = string.Empty;

    public IReadOnlyList<ReviewFinding> Findings { get; init; } = [];

    public TokenUsage Usage { get; init; } = new();

    public int ChunkCount { get; init; }

    public bool Truncated { get; init; }
}

/// <summary>Token counts and latency of the underlying model calls.</summary>
public sealed class TokenUsage
{
    public int PromptTokens { get; init; }

    public int CompletionTokens { get; init; }

    public long LatencyMs { get; init; }
}
