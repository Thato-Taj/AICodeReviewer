using CodeReviewer.Api.Models;
using CodeReviewer.Api.Services.GitHub;

namespace CodeReviewer.Api.Tests;

/// <summary>In-memory GitHub client so webhook tests never touch the network.</summary>
public sealed class FakeGitHubClient : IGitHubClient
{
    public const string Diff = """
        diff --git a/src/A.cs b/src/A.cs
        --- a/src/A.cs
        +++ b/src/A.cs
        @@ -1,2 +1,3 @@
         var x = 1;
        +var y = x.Null();
        """;

    public List<GitHubReviewJob> DiffRequests { get; } = [];

    public List<(GitHubReviewJob Job, IReadOnlyList<ReviewFinding> Findings)> PostedReviews { get; } = [];

    public Task<string> GetPullRequestDiffAsync(
        string owner,
        string repository,
        int pullRequestNumber,
        CancellationToken cancellationToken)
    {
        DiffRequests.Add(new GitHubReviewJob(owner, repository, pullRequestNumber, "sha"));
        return Task.FromResult(Diff);
    }

    public Task PostReviewAsync(
        GitHubReviewJob job,
        string diff,
        string summary,
        IReadOnlyList<ReviewFinding> findings,
        CancellationToken cancellationToken)
    {
        PostedReviews.Add((job, findings));
        return Task.CompletedTask;
    }
}
