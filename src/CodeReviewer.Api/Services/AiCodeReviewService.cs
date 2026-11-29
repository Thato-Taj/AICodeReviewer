using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodeReviewer.Api.Models;
using CodeReviewer.Api.Prompts;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace CodeReviewer.Api.Services;

/// <summary>
/// Chunks a diff, reviews each chunk with the configured <see cref="IChatClient"/>,
/// and merges typed findings into a single response.
/// </summary>
public sealed class AiCodeReviewService(
    IChatClient chatClient,
    DiffChunker diffChunker,
    IMemoryCache cache,
    IOptions<AzureOpenAiOptions> aiOptions,
    IOptions<ReviewOptions> reviewOptions,
    ILogger<AiCodeReviewService> logger) : ICodeReviewService
{
    private const int MaxSummaryCharacters = 2_000;
    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    public async Task<CodeReviewResponse> ReviewAsync(CodeReviewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var options = reviewOptions.Value;
        var diff = request.Diff ?? DiffChunker.FormatFiles(request.Files!);
        var deployment = string.IsNullOrWhiteSpace(request.ModelDeployment)
            ? aiOptions.Value.Deployment
            : request.ModelDeployment!;

        var cacheKey = BuildCacheKey(diff, deployment, request.FocusAreas);
        if (cache.TryGetValue<ReviewResult>(cacheKey, out var cached) && cached is not null)
        {
            logger.LogInformation(
                "Review served from cache. Model={Model} Findings={FindingCount}",
                cached.Model,
                cached.Findings.Count);

            return cached.ToResponse(latencyMs: 0);
        }

        var chunks = diffChunker.Chunk(diff);
        var truncated = chunks.Count > options.MaxChunks;
        var selected = truncated ? chunks.Take(options.MaxChunks).ToArray() : chunks.ToArray();

        var stopwatch = Stopwatch.StartNew();
        using var gate = new SemaphoreSlim(Math.Max(1, options.MaxConcurrentChunks));

        var chunkResults = await Task.WhenAll(
            selected.Select(chunk => ReviewChunkAsync(chunk, request, deployment, gate, cancellationToken)));

        stopwatch.Stop();

        var findings = chunkResults
            .SelectMany(result => result.Findings)
            .DistinctBy(finding => (finding.File, finding.StartLine, finding.Category, finding.Title))
            .OrderByDescending(finding => finding.Severity)
            .ThenBy(finding => finding.File, StringComparer.Ordinal)
            .ThenBy(finding => finding.StartLine)
            .ToArray();

        var summary = BuildSummary(chunkResults);
        var result = new ReviewResult(
            deployment,
            summary,
            findings,
            chunkResults.Sum(r => r.PromptTokens),
            chunkResults.Sum(r => r.CompletionTokens),
            selected.Length,
            truncated);

        if (options.CacheMinutes > 0)
        {
            cache.Set(
                cacheKey,
                result,
                new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(options.CacheMinutes),
                    Size = 1,
                });
        }

        logger.LogInformation(
            "Review completed. Model={Model} Chunks={ChunkCount} Findings={FindingCount} PromptTokens={PromptTokens} CompletionTokens={CompletionTokens} LatencyMs={LatencyMs} Truncated={Truncated}",
            result.Model,
            result.ChunkCount,
            result.Findings.Count,
            result.PromptTokens,
            result.CompletionTokens,
            stopwatch.ElapsedMilliseconds,
            truncated);

        return result.ToResponse(stopwatch.ElapsedMilliseconds);
    }

    private async Task<ChunkResult> ReviewChunkAsync(
        DiffChunk chunk,
        CodeReviewRequest request,
        string deployment,
        SemaphoreSlim gate,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, SystemPrompt.Text),
                new(ChatRole.User, BuildUserMessage(chunk, request)),
            };

            var chatOptions = new ChatOptions
            {
                ModelId = deployment,
                MaxOutputTokens = aiOptions.Value.MaxOutputTokens,
                Temperature = (float)aiOptions.Value.Temperature,
                ResponseFormat = ChatResponseFormat.ForJsonSchema<ReviewPayload>(),
            };

            var response = await chatClient
                .GetResponseAsync(messages, chatOptions, cancellationToken)
                .ConfigureAwait(false);

            var payload = ParsePayload(response.Text, chunk);
            var findings = MapFindings(payload, chunk).ToArray();

            return new ChunkResult(
                payload.Summary?.Trim(),
                findings,
                (int)(response.Usage?.InputTokenCount ?? 0),
                (int)(response.Usage?.OutputTokenCount ?? 0));
        }
        finally
        {
            gate.Release();
        }
    }

    private static string BuildUserMessage(DiffChunk chunk, CodeReviewRequest request)
    {
        var builder = new StringBuilder();
        builder.Append("Review the following change.\n");
        builder.Append("language=").Append(SanitizeHint(request.LanguageHint)).Append('\n');

        if (request.FocusAreas is { Count: > 0 })
        {
            builder.Append("focus=").Append(string.Join(',', request.FocusAreas)).Append('\n');
        }

        builder.Append("truncated=").Append(chunk.Truncated ? "yes" : "no").Append('\n');
        builder.Append(SystemPrompt.UntrustedStartTag).Append('\n');
        builder.Append(chunk.Text).Append('\n');
        builder.Append(SystemPrompt.UntrustedEndTag);

        return builder.ToString();
    }

    private static string SanitizeHint(string? hint)
    {
        if (string.IsNullOrWhiteSpace(hint))
        {
            return "auto";
        }

        var filtered = new string(hint.Where(char.IsLetterOrDigit).ToArray());
        return filtered.Length == 0 ? "auto" : filtered[..Math.Min(filtered.Length, 20)].ToLowerInvariant();
    }

    private static ReviewPayload ParsePayload(string? text, DiffChunk chunk)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new CodeReviewException("The model returned an empty response.");
        }

        var json = StripCodeFence(text);

        try
        {
            return JsonSerializer.Deserialize<ReviewPayload>(json, PayloadJson)
                ?? throw new CodeReviewException("The model returned an empty JSON payload.");
        }
        catch (JsonException ex)
        {
            throw new CodeReviewException($"The model returned malformed JSON for {chunk.Path}.", ex);
        }
    }

    private static string StripCodeFence(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var firstLineBreak = trimmed.IndexOf('\n');
        if (firstLineBreak < 0)
        {
            return trimmed;
        }

        var body = trimmed[(firstLineBreak + 1)..];
        var closingFence = body.LastIndexOf("```", StringComparison.Ordinal);
        return closingFence >= 0 ? body[..closingFence].Trim() : body.Trim();
    }

    private static IEnumerable<ReviewFinding> MapFindings(ReviewPayload payload, DiffChunk chunk)
    {
        foreach (var finding in payload.Findings ?? [])
        {
            if (string.IsNullOrWhiteSpace(finding.Title) || string.IsNullOrWhiteSpace(finding.Explanation))
            {
                continue;
            }

            if (!Enum.TryParse<ReviewCategory>(finding.Category, ignoreCase: true, out var category))
            {
                continue;
            }

            var severity = Enum.TryParse<Severity>(finding.Severity, ignoreCase: true, out var parsedSeverity)
                ? parsedSeverity
                : Severity.Medium;

            var start = Math.Max(finding.StartLine ?? 0, 0);
            var end = Math.Max(finding.EndLine ?? start, start);

            yield return new ReviewFinding
            {
                File = string.IsNullOrWhiteSpace(finding.File) ? chunk.Path : finding.File.Trim(),
                StartLine = start,
                EndLine = end,
                Severity = severity,
                Category = category,
                Title = finding.Title.Trim(),
                Explanation = finding.Explanation.Trim(),
                Suggestion = string.IsNullOrWhiteSpace(finding.Suggestion) ? null : finding.Suggestion.Trim(),
                Confidence = Math.Clamp(finding.Confidence ?? 0.5, 0d, 1d),
            };
        }
    }

    private static string BuildSummary(IReadOnlyList<ChunkResult> results)
    {
        var summaries = results
            .Select(result => result.Summary)
            .Where(summary => !string.IsNullOrWhiteSpace(summary))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var summary = string.Join(' ', summaries);
        return summary.Length <= MaxSummaryCharacters ? summary : summary[..MaxSummaryCharacters];
    }

    private static string BuildCacheKey(
        string diff,
        string deployment,
        IReadOnlyList<ReviewCategory>? focusAreas)
    {
        var focus = focusAreas is { Count: > 0 }
            ? string.Join(',', focusAreas.OrderBy(area => area))
            : "all";

        var material = $"{diff}\u0000{deployment}\u0000{focus}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }

    private sealed record ChunkResult(
        string? Summary,
        IReadOnlyList<ReviewFinding> Findings,
        int PromptTokens,
        int CompletionTokens);

    private sealed record ReviewResult(
        string Model,
        string Summary,
        IReadOnlyList<ReviewFinding> Findings,
        int PromptTokens,
        int CompletionTokens,
        int ChunkCount,
        bool Truncated)
    {
        public CodeReviewResponse ToResponse(long latencyMs) => new()
        {
            ReviewId = Guid.NewGuid(),
            CreatedAt = DateTimeOffset.UtcNow,
            Model = Model,
            Summary = Summary,
            Findings = Findings,
            Usage = new TokenUsage
            {
                PromptTokens = PromptTokens,
                CompletionTokens = CompletionTokens,
                LatencyMs = latencyMs,
            },
            ChunkCount = ChunkCount,
            Truncated = Truncated,
        };
    }
}
