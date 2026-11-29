using System.Text;
using System.Text.Json;
using CodeReviewer.Api.Models;
using CodeReviewer.Api.Services.GitHub;
using Microsoft.Extensions.Options;

namespace CodeReviewer.Api.Endpoints;

/// <summary>
/// GitHub webhook receiver. Verifies the HMAC signature, acknowledges immediately, and
/// queues the expensive review work for <see cref="GitHubReviewWorker"/>.
/// </summary>
public static class GitHubWebhookEndpoints
{
    public const string SignatureHeader = "X-Hub-Signature-256";
    public const string EventHeader = "X-GitHub-Event";

    private static readonly string[] ReviewActions = ["opened", "synchronize", "reopened"];

    public static IEndpointRouteBuilder MapGitHubWebhookEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/webhooks/github", HandleWebhookAsync)
            .AllowAnonymous()
            .WithTags("GitHub")
            .WithName("GitHubWebhook")
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static async Task<IResult> HandleWebhookAsync(
        HttpRequest request,
        IOptions<GitHubOptions> options,
        IGitHubReviewQueue queue,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var logger = loggerFactory.CreateLogger(typeof(GitHubWebhookEndpoints));

        if (string.IsNullOrWhiteSpace(settings.WebhookSecret))
        {
            return Results.Problem("The GitHub webhook is not configured.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var payload = await ReadBodyAsync(request, cancellationToken).ConfigureAwait(false);
        var signature = request.Headers[SignatureHeader].ToString();

        if (string.IsNullOrEmpty(signature))
        {
            return Results.Problem($"Missing {SignatureHeader} header.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (!WebhookSignature.IsValid(payload, signature, settings.WebhookSecret))
        {
            logger.LogWarning("Rejected GitHub webhook with an invalid signature. RemoteIp={RemoteIp}", request.HttpContext.Connection.RemoteIpAddress);
            return Results.Problem("Invalid webhook signature.", statusCode: StatusCodes.Status401Unauthorized);
        }

        var eventName = request.Headers[EventHeader].ToString();

        if (string.Equals(eventName, "ping", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Ok(new { ok = true, message = "pong" });
        }

        if (!string.Equals(eventName, "pull_request", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Ok(new { ok = true, ignored = eventName });
        }

        if (!settings.Enabled)
        {
            return Results.Problem("GitHub reviews are disabled.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var parsed = TryParsePullRequest(payload);

        if (parsed.Job is null)
        {
            return Results.Ok(new { ok = true, ignored = parsed.Action });
        }

        if (!queue.TryEnqueue(parsed.Job))
        {
            return Results.Problem("The review queue is full. Retry later.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        return Results.Accepted(value: new { ok = true, queued = true, action = parsed.Action });
    }

    private static async Task<string> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    private static (GitHubReviewJob? Job, string? Action) TryParsePullRequest(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;

            var action = root.TryGetProperty("action", out var actionElement) ? actionElement.GetString() : null;

            if (action is null || !ReviewActions.Contains(action, StringComparer.Ordinal))
            {
                return (null, action);
            }

            if (!root.TryGetProperty("number", out var numberElement) ||
                !root.TryGetProperty("pull_request", out var pullRequest) ||
                !pullRequest.TryGetProperty("head", out var head) ||
                !head.TryGetProperty("sha", out var shaElement) ||
                !root.TryGetProperty("repository", out var repository))
            {
                return (null, action);
            }

            var sha = shaElement.GetString();
            var repositoryName = repository.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
            var owner = repository.TryGetProperty("owner", out var ownerElement) &&
                        ownerElement.TryGetProperty("login", out var loginElement)
                ? loginElement.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(sha) || string.IsNullOrWhiteSpace(repositoryName) || string.IsNullOrWhiteSpace(owner))
            {
                return (null, action);
            }

            return (new GitHubReviewJob(owner, repositoryName, numberElement.GetInt32(), sha), action);
        }
        catch (JsonException)
        {
            return (null, "invalid-json");
        }
    }
}
