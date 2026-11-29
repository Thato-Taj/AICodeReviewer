using System.Net;
using System.Net.Http.Json;
using CodeReviewer.Api.Models;
using CodeReviewer.Api.Services;

namespace CodeReviewer.Api.Tests;

public sealed class ReviewEndpointTests
{
    private const string SimpleDiff = """
        diff --git a/src/A.cs b/src/A.cs
        --- a/src/A.cs
        +++ b/src/A.cs
        @@ -1,2 +1,3 @@
         var x = 1;
        +var y = x.Null();
        """;

    private const string ApiKeyHeader = "X-API-Key";

    [Fact]
    public async Task Health_IsAnonymousAndHealthy()
    {
        using var factory = new TestApiFactory(new FakeChatClient());
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health", CancellationToken.None);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("healthy", await response.Content.ReadAsStringAsync(CancellationToken.None), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Review_WithoutApiKey_ReturnsUnauthorized()
    {
        using var factory = new TestApiFactory(new FakeChatClient());
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/review",
            new { diff = SimpleDiff },
            CancellationToken.None);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("ApiKey", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Review_WithWrongApiKey_ReturnsUnauthorized()
    {
        using var factory = new TestApiFactory(new FakeChatClient());
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyHeader, "definitely-not-the-key");

        var response = await client.PostAsJsonAsync(
            "/api/review",
            new { diff = SimpleDiff },
            CancellationToken.None);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Review_ValidRequest_ReturnsStructuredFindings()
    {
        var chat = new FakeChatClient();
        using var factory = new TestApiFactory(chat);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyHeader, TestApiFactory.ApiKey);

        var response = await client.PostAsJsonAsync(
            "/api/review",
            new { diff = SimpleDiff, languageHint = "csharp" },
            CancellationToken.None);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var review = await response.Content.ReadFromJsonAsync<CodeReviewResponse>(CancellationToken.None);

        Assert.NotNull(review);
        var finding = Assert.Single(review!.Findings);
        Assert.Equal("src/A.cs", finding.File);
        Assert.Equal(Severity.High, finding.Severity);
        Assert.Equal(TestApiFactory.Deployment, review.Model);
        Assert.Equal(1, chat.CallCount);
    }

    [Fact]
    public async Task Review_WithoutDiffOrFiles_ReturnsValidationProblem()
    {
        using var factory = new TestApiFactory(new FakeChatClient());
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyHeader, TestApiFactory.ApiKey);

        var response = await client.PostAsJsonAsync(
            "/api/review",
            new { },
            CancellationToken.None);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var problem = await response.Content.ReadAsStringAsync(CancellationToken.None);
        Assert.Contains("diff", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Review_ModelFailure_ReturnsBadGateway()
    {
        var chat = new FakeChatClient().WithResponse("not json at all");
        using var factory = new TestApiFactory(chat);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyHeader, TestApiFactory.ApiKey);

        var response = await client.PostAsJsonAsync(
            "/api/review",
            new { diff = SimpleDiff },
            CancellationToken.None);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
    }

    [Fact]
    public async Task Review_WhenModelIsNotConfigured_ReturnsServiceUnavailable()
    {
        var chat = new FakeChatClient().WithFailure(
            new CodeReviewUnavailableException("AzureOpenAi:Endpoint is not configured."));
        using var factory = new TestApiFactory(chat);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyHeader, TestApiFactory.ApiKey);

        var response = await client.PostAsJsonAsync(
            "/api/review",
            new { diff = SimpleDiff },
            CancellationToken.None);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Review_ExceedingRateLimit_ReturnsTooManyRequests()
    {
        using var factory = new TestApiFactory(new FakeChatClient(), permitLimit: 2);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyHeader, TestApiFactory.ApiKey);

        var statuses = new List<HttpStatusCode>();

        for (var attempt = 0; attempt < 4; attempt++)
        {
            var response = await client.PostAsJsonAsync(
                "/api/review",
                new { diff = SimpleDiff },
                CancellationToken.None);
            statuses.Add(response.StatusCode);
        }

        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }
}
