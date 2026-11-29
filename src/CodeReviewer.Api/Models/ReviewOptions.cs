using System.ComponentModel.DataAnnotations;

namespace CodeReviewer.Api.Models;

/// <summary>
/// Token and cost guardrails for review requests.
/// </summary>
public sealed class ReviewOptions
{
    public const string SectionName = "Review";

    /// <summary>Maximum characters of diff text handed to a single model call.</summary>
    [Range(1_000, 1_000_000)]
    public int MaxDiffCharacters { get; set; } = 30_000;

    /// <summary>Maximum number of model calls per review request.</summary>
    [Range(1, 50)]
    public int MaxChunks { get; set; } = 8;

    /// <summary>Largest request body accepted for a single review, in characters.</summary>
    [Range(1_000, 10_000_000)]
    public int MaxRequestBodyCharacters { get; set; } = 400_000;

    /// <summary>Number of chunk reviews allowed to run in parallel.</summary>
    [Range(1, 10)]
    public int MaxConcurrentChunks { get; set; } = 3;

    /// <summary>How long a review result stays cached, keyed by diff hash and deployment.</summary>
    [Range(0, 10_080)]
    public int CacheMinutes { get; set; } = 1440;
}
