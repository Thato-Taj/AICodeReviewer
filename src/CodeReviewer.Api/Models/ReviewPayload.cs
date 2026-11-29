namespace CodeReviewer.Api.Models;

/// <summary>
/// Tolerant mirror of the JSON the model is asked to produce. Kept separate from
/// <see cref="CodeReviewResponse"/> so unknown or malformed fields can be dropped
/// instead of failing the whole request.
/// </summary>
internal sealed class ReviewPayload
{
    public string? Summary { get; set; }

    public List<FindingPayload>? Findings { get; set; }
}

internal sealed class FindingPayload
{
    public string? File { get; set; }

    public int? StartLine { get; set; }

    public int? EndLine { get; set; }

    public string? Severity { get; set; }

    public string? Category { get; set; }

    public string? Title { get; set; }

    public string? Explanation { get; set; }

    public string? Suggestion { get; set; }

    public double? Confidence { get; set; }
}
