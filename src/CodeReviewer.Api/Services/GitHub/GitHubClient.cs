using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodeReviewer.Api.Models;
using Microsoft.Extensions.Options;

namespace CodeReviewer.Api.Services.GitHub;

public interface IGitHubClient
{
    Task<string> GetPullRequestDiffAsync(
        string owner,
        string repository,
        int pullRequestNumber,
        CancellationToken cancellationToken);

    Task PostReviewAsync(
        GitHubReviewJob job,
        string diff,
        string summary,
        IReadOnlyList<ReviewFinding> findings,
        CancellationToken cancellationToken);
}

/// <summary>
/// Minimal GitHub REST client: reads the PR diff and posts a single COMMENT review
/// with optional inline comments. Resilience (retries on 429/5xx) is applied to the
/// underlying HttpClient.
/// </summary>
public sealed class GitHubClient(HttpClient httpClient, IOptions<GitHubOptions> options) : IGitHubClient
{
    private const int MaxInlineComments = 30;
    private const int MaxCommentCharacters = 6_000;
    private const int MaxBodyCharacters = 60_000;
    private const int MaxErrorBodyCharacters = 500;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<string> GetPullRequestDiffAsync(
        string owner,
        string repository,
        int pullRequestNumber,
        CancellationToken cancellationToken)
    {
        var token = RequireToken();

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"repos/{owner}/{repository}/pulls/{pullRequestNumber}");

        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github.v3.diff");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task PostReviewAsync(
        GitHubReviewJob job,
        string diff,
        string summary,
        IReadOnlyList<ReviewFinding> findings,
        CancellationToken cancellationToken)
    {
        var token = RequireToken();
        var changedFiles = ExtractChangedFiles(diff);

        var comments = options.Value.InlineComments
            ? findings
                .Where(finding => finding.StartLine > 0 && changedFiles.Contains(finding.File))
                .Take(MaxInlineComments)
                .Select(finding => new ReviewComment
                {
                    Path = finding.File,
                    Line = finding.StartLine,
                    Body = FormatComment(finding),
                })
                .ToArray()
            : [];

        var payload = new ReviewRequest
        {
            CommitId = job.HeadSha,
            Body = FormatBody(summary, findings),
            Comments = comments,
        };

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"repos/{job.Owner}/{job.Repository}/pulls/{job.PullRequestNumber}/reviews")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json"),
        };

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException(
                $"GitHub review post failed with {(int)response.StatusCode}: {Truncate(errorBody, MaxErrorBodyCharacters)}",
                null,
                response.StatusCode);
        }
    }

    private string RequireToken()
    {
        var token = options.Value.Token;

        return string.IsNullOrWhiteSpace(token)
            ? throw new InvalidOperationException("GitHub:Token is not configured.")
            : token;
    }

    private static HashSet<string> ExtractChangedFiles(string diff)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);

        foreach (var line in diff.Split('\n'))
        {
            if (line.StartsWith("+++ b/", StringComparison.Ordinal))
            {
                files.Add(line[6..].Trim());
                continue;
            }

            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                var index = line.LastIndexOf(" b/", StringComparison.Ordinal);

                if (index >= 0)
                {
                    files.Add(line[(index + 3)..].Trim());
                }
            }
        }

        return files;
    }

    private static string FormatComment(ReviewFinding finding)
    {
        var builder = new StringBuilder();
        builder.Append("**[").Append(finding.Severity).Append(' ').Append(finding.Category).Append("] ")
            .Append(finding.Title).Append("**\n\n");
        builder.Append(finding.Explanation);

        if (!string.IsNullOrWhiteSpace(finding.Suggestion))
        {
            builder.Append("\n\n```\n").Append(finding.Suggestion).Append("\n```");
        }

        builder.Append("\n\n<sub>AI review · confidence ")
            .Append(finding.Confidence.ToString("P0", CultureInfo.InvariantCulture))
            .Append("</sub>");

        return Truncate(builder.ToString(), MaxCommentCharacters);
    }

    private static string FormatBody(string summary, IReadOnlyList<ReviewFinding> findings)
    {
        var builder = new StringBuilder();
        builder.Append("## AI Code Review\n\n");
        builder.Append(string.IsNullOrWhiteSpace(summary) ? "No summary was produced." : summary).Append('\n');

        if (findings.Count == 0)
        {
            builder.Append("\nNo defects found in the reviewed changes.");
            return builder.ToString();
        }

        builder.Append("\n### Findings\n");

        foreach (var finding in findings.OrderByDescending(f => f.Severity))
        {
            builder.Append("- **").Append(finding.Severity).Append("** · ").Append(finding.Category)
                .Append(" · `").Append(finding.File).Append(':').Append(finding.StartLine)
                .Append("` — ").Append(finding.Title).Append('\n');
        }

        return Truncate(builder.ToString(), MaxBodyCharacters);
    }

    private static string Truncate(string text, int maxCharacters)
        => text.Length <= maxCharacters ? text : string.Concat(text.AsSpan(0, maxCharacters), "…");

    private sealed class ReviewRequest
    {
        [JsonPropertyName("commit_id")]
        public string CommitId { get; init; } = string.Empty;

        [JsonPropertyName("body")]
        public string Body { get; init; } = string.Empty;

        [JsonPropertyName("event")]
        public string Event { get; init; } = "COMMENT";

        [JsonPropertyName("comments")]
        public IReadOnlyList<ReviewComment> Comments { get; init; } = [];
    }

    private sealed class ReviewComment
    {
        [JsonPropertyName("path")]
        public string Path { get; init; } = string.Empty;

        [JsonPropertyName("line")]
        public int Line { get; init; }

        [JsonPropertyName("side")]
        public string Side { get; init; } = "RIGHT";

        [JsonPropertyName("body")]
        public string Body { get; init; } = string.Empty;
    }
}
