using System.ComponentModel.DataAnnotations;

namespace CodeReviewer.Api.Models;

/// <summary>
/// Shared secret clients must present in the X-API-Key header to call /api/review.
/// </summary>
public sealed class ApiAuthOptions
{
    public const string SectionName = "ApiAuth";

    [Required]
    [MinLength(32)]
    public string ApiKey { get; set; } = string.Empty;
}
