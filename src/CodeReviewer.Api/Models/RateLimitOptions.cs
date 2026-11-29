using System.ComponentModel.DataAnnotations;

namespace CodeReviewer.Api.Models;

/// <summary>
/// Partitioned rate limiting that protects the Azure OpenAI TPM quota.
/// </summary>
public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimiting";

    [Range(1, 10_000)]
    public int PermitLimit { get; set; } = 10;

    [Range(1, 1440)]
    public int WindowMinutes { get; set; } = 1;
}
