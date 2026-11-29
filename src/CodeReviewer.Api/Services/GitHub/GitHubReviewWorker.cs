using CodeReviewer.Api.Models;
using Microsoft.Extensions.Options;

namespace CodeReviewer.Api.Services.GitHub;

/// <summary>
/// Drains <see cref="IGitHubReviewQueue"/>, reviews each pull request diff, and posts
/// the result back as a GitHub review. Disabled unless GitHub:Enabled is true.
/// </summary>
public sealed class GitHubReviewWorker(
    IGitHubReviewQueue queue,
    IGitHubClient gitHubClient,
    IServiceScopeFactory scopeFactory,
    IOptions<GitHubOptions> options,
    ILogger<GitHubReviewWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            logger.LogInformation("GitHub review worker is disabled (GitHub:Enabled=false).");
            return;
        }

        await foreach (var job in queue.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                var diff = await gitHubClient
                    .GetPullRequestDiffAsync(job.Owner, job.Repository, job.PullRequestNumber, stoppingToken)
                    .ConfigureAwait(false);

                using var scope = scopeFactory.CreateScope();
                var reviewService = scope.ServiceProvider.GetRequiredService<ICodeReviewService>();

                var review = await reviewService
                    .ReviewAsync(new CodeReviewRequest { Diff = diff }, stoppingToken)
                    .ConfigureAwait(false);

                await gitHubClient
                    .PostReviewAsync(job, diff, review.Summary, review.Findings, stoppingToken)
                    .ConfigureAwait(false);

                logger.LogInformation(
                    "Reviewed pull request. Repository={Owner}/{Repository} Number={Number} Findings={FindingCount} Truncated={Truncated}",
                    job.Owner,
                    job.Repository,
                    job.PullRequestNumber,
                    review.Findings.Count,
                    review.Truncated);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex,
                    "Failed to review pull request. Repository={Owner}/{Repository} Number={Number}",
                    job.Owner,
                    job.Repository,
                    job.PullRequestNumber);
            }
        }
    }
}
