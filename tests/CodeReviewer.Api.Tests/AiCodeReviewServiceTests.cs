using CodeReviewer.Api.Models;
using CodeReviewer.Api.Prompts;
using CodeReviewer.Api.Services;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CodeReviewer.Api.Tests;

public sealed class AiCodeReviewServiceTests
{
    private const string SimpleDiff = """
        diff --git a/src/A.cs b/src/A.cs
        --- a/src/A.cs
        +++ b/src/A.cs
        @@ -1,2 +1,3 @@
         var x = 1;
        +var y = x.Null();
        """;

    private const string TwoFileDiff = """
        diff --git a/src/A.cs b/src/A.cs
        --- a/src/A.cs
        +++ b/src/A.cs
        @@ -1,2 +1,3 @@
         var x = 1;
        +var y = x.Null();
        diff --git a/src/B.cs b/src/B.cs
        --- a/src/B.cs
        +++ b/src/B.cs
        @@ -1,2 +1,3 @@
         var a = 1;
        +var b = a.Null();
        """;

    [Fact]
    public async Task Review_SendsSystemPromptAndWrapsDiffInUntrustedDelimiters()
    {
        var chat = new FakeChatClient();
        var service = CreateService(chat);

        await service.ReviewAsync(new CodeReviewRequest { Diff = SimpleDiff }, CancellationToken.None);

        Assert.Equal(2, chat.LastMessages.Count);
        Assert.Equal(ChatRole.System, chat.LastMessages[0].Role);
        Assert.Contains(SystemPrompt.InjectionGuardrail, chat.LastMessages[0].Text, StringComparison.Ordinal);

        var userText = chat.LastMessages[1].Text;
        Assert.Equal(ChatRole.User, chat.LastMessages[1].Role);
        Assert.Contains(SystemPrompt.UntrustedStartTag, userText, StringComparison.Ordinal);

        var diffStart = userText.IndexOf("+var y = x.Null();", StringComparison.Ordinal);
        var untrustedStart = userText.IndexOf(SystemPrompt.UntrustedStartTag, StringComparison.Ordinal);
        var diffEnd = userText.IndexOf(SystemPrompt.UntrustedEndTag, StringComparison.Ordinal);
        Assert.True(diffStart > untrustedStart, "The diff content should be inside the untrusted block.");
        Assert.True(diffEnd > diffStart, "The untrusted block must be closed after the diff content.");

        Assert.Equal(1500, chat.LastOptions!.MaxOutputTokens);
        Assert.NotNull(chat.LastOptions.ResponseFormat);
    }

    [Fact]
    public async Task Review_MapsModelJsonIntoStructuredFindings()
    {
        var chat = new FakeChatClient();
        var service = CreateService(chat);

        var response = await service.ReviewAsync(
            new CodeReviewRequest { Diff = SimpleDiff },
            CancellationToken.None);

        var finding = Assert.Single(response.Findings);
        Assert.Equal("src/A.cs", finding.File);
        Assert.Equal(Severity.High, finding.Severity);
        Assert.Equal(ReviewCategory.Bug, finding.Category);
        Assert.InRange(finding.Confidence, 0.8, 0.85);
        Assert.Equal("Adds a helper that can dereference null.", response.Summary);
        Assert.Equal(120, response.Usage.PromptTokens);
        Assert.Equal(45, response.Usage.CompletionTokens);
        Assert.Equal(1, response.ChunkCount);
        Assert.False(response.Truncated);
        Assert.NotEqual(Guid.Empty, response.ReviewId);
    }

    [Fact]
    public async Task Review_MalformedJson_ThrowsCodeReviewException()
    {
        var chat = new FakeChatClient().WithResponse("I think the code is fine!");
        var service = CreateService(chat);

        await Assert.ThrowsAsync<CodeReviewException>(() =>
            service.ReviewAsync(new CodeReviewRequest { Diff = SimpleDiff }, CancellationToken.None));
    }

    [Fact]
    public async Task Review_SameDiffTwice_ServesSecondFromCache()
    {
        var chat = new FakeChatClient();
        using var cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 128 });
        var service = CreateService(chat, cache: cache);
        var request = new CodeReviewRequest { Diff = SimpleDiff };

        var first = await service.ReviewAsync(request, CancellationToken.None);
        var second = await service.ReviewAsync(request, CancellationToken.None);

        Assert.Equal(1, chat.CallCount);
        Assert.Equal(first.Findings.Count, second.Findings.Count);
        Assert.Equal(first.Summary, second.Summary);
        Assert.Equal(0, second.Usage.LatencyMs);
    }

    [Fact]
    public async Task Review_DiffLargerThanMaxChunks_TruncatesAndStopsCalling()
    {
        var chat = new FakeChatClient();
        var service = CreateService(chat, new ReviewOptions { MaxChunks = 1 });

        var response = await service.ReviewAsync(
            new CodeReviewRequest { Diff = TwoFileDiff },
            CancellationToken.None);

        Assert.True(response.Truncated);
        Assert.Equal(1, response.ChunkCount);
        Assert.Equal(1, chat.CallCount);
    }

    [Fact]
    public async Task Review_UnknownCategoryOrEmptyTitle_IsDropped()
    {
        var chat = new FakeChatClient().WithResponse("""
            {
              "summary": "Mixed quality output.",
              "findings": [
                { "file": "src/A.cs", "startLine": 1, "severity": "Low", "category": "Style", "title": "Nit", "explanation": "x" },
                { "file": "src/A.cs", "startLine": 1, "severity": "Low", "category": "Bug", "title": "", "explanation": "" },
                { "file": "src/A.cs", "startLine": 1, "endLine": 2, "severity": "not-a-severity", "category": "Security", "title": "SQL injection", "explanation": "Concatenated query." }
              ]
            }
            """);
        var service = CreateService(chat);

        var response = await service.ReviewAsync(
            new CodeReviewRequest { Diff = SimpleDiff },
            CancellationToken.None);

        var finding = Assert.Single(response.Findings);
        Assert.Equal("SQL injection", finding.Title);
        Assert.Equal(Severity.Medium, finding.Severity);
        Assert.Equal(ReviewCategory.Security, finding.Category);
    }

    [Fact]
    public async Task Review_FilesInput_IsRenderedAsDiff()
    {
        var chat = new FakeChatClient();
        var service = CreateService(chat);

        var response = await service.ReviewAsync(
            new CodeReviewRequest { Files = [new SourceFile("src/New.cs", "var x = 1;")] },
            CancellationToken.None);

        Assert.Contains("+var x = 1;", chat.LastMessages[1].Text, StringComparison.Ordinal);
        Assert.Single(response.Findings);
    }

    private static AiCodeReviewService CreateService(
        FakeChatClient chat,
        ReviewOptions? reviewOptions = null,
        IMemoryCache? cache = null)
    {
        var options = reviewOptions ?? new ReviewOptions();

        return new AiCodeReviewService(
            chat,
            new DiffChunker(Options.Create(options)),
            cache ?? new MemoryCache(new MemoryCacheOptions { SizeLimit = 128 }),
            Options.Create(new AzureOpenAiOptions
            {
                Endpoint = "https://example.openai.azure.com/",
                Deployment = "gpt-4o-mini",
                MaxOutputTokens = 1500,
            }),
            Options.Create(options),
            NullLogger<AiCodeReviewService>.Instance);
    }
}
