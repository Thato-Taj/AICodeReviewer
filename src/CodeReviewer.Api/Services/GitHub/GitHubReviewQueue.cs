using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CodeReviewer.Api.Models;
using Microsoft.Extensions.Options;

namespace CodeReviewer.Api.Services.GitHub;

/// <summary>A pull request awaiting an automated review.</summary>
public sealed record GitHubReviewJob(string Owner, string Repository, int PullRequestNumber, string HeadSha);

public interface IGitHubReviewQueue
{
    bool TryEnqueue(GitHubReviewJob job);

    IAsyncEnumerable<GitHubReviewJob> ReadAllAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Bounded in-memory queue so the webhook can answer GitHub well inside its timeout.
/// When full the oldest job is dropped, because the newest commit is the one that matters.
/// </summary>
public sealed class GitHubReviewQueue(IOptions<GitHubOptions> options) : IGitHubReviewQueue
{
    private readonly Channel<GitHubReviewJob> _channel = Channel.CreateBounded<GitHubReviewJob>(
        new BoundedChannelOptions(Math.Max(1, options.Value.MaxQueuedReviews))
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

    public bool TryEnqueue(GitHubReviewJob job) => _channel.Writer.TryWrite(job);

    public async IAsyncEnumerable<GitHubReviewJob> ReadAllAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var job in _channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return job;
        }
    }
}
