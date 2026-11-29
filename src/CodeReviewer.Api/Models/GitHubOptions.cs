using System.ComponentModel.DataAnnotations;

namespace CodeReviewer.Api.Models;

/// <summary>
/// GitHub App / PAT settings used by the pull request webhook worker.
/// </summary>
public sealed class GitHubOptions
{
    public const string SectionName = "GitHub";

    /// <summary>When false the webhook endpoint answers 503 and no comments are posted.</summary>
    public bool Enabled { get; set; }

    /// <summary>Secret configured on the GitHub webhook, used to verify X-Hub-Signature-256.</summary>
    public string? WebhookSecret { get; set; }

    /// <summary>Token with pull-requests:write scope, used to read diffs and post reviews.</summary>
    public string? Token { get; set; }

    [Range(1, 500)]
    public int MaxQueuedReviews { get; set; } = 20;

    /// <summary>Post per-finding inline comments in addition to the summary review body.</summary>
    public bool InlineComments { get; set; } = true;
}
