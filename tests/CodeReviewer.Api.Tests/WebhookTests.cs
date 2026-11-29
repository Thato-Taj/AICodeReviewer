using System.Net;
using System.Text;
using CodeReviewer.Api.Services.GitHub;

namespace CodeReviewer.Api.Tests;

public sealed class WebhookTests
{
    private const string PingPayload = """
        { "zen": "Keep it logically awesome.", "hook_id": 42 }
        """;

    private const string PullRequestPayload = """
        {
          "action": "opened",
          "number": 7,
          "pull_request": { "head": { "sha": "abc123def456" } },
          "repository": { "name": "repo", "owner": { "login": "owner" } }
        }
        """;

    [Fact]
    public async Task Ping_WithValidSignature_ReturnsOk()
    {
        using var factory = new TestApiFactory(new FakeChatClient());
        using var client = factory.CreateClient();

        var response = await SendAsync(client, "ping", PingPayload, WebhookSignature.Compute(PingPayload, TestApiFactory.WebhookSecret));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task InvalidSignature_ReturnsUnauthorized()
    {
        using var factory = new TestApiFactory(new FakeChatClient());
        using var client = factory.CreateClient();

        var response = await SendAsync(client, "ping", PingPayload, "sha256=deadbeef");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task MissingSignatureHeader_ReturnsBadRequest()
    {
        using var factory = new TestApiFactory(new FakeChatClient());
        using var client = factory.CreateClient();

        var response = await SendAsync(client, "ping", PingPayload, signature: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task PullRequest_WhenEnabled_IsQueuedWithAccepted()
    {
        var factory = new TestApiFactory(new FakeChatClient(), githubEnabled: true);
        using var client = factory.CreateClient();

        var response = await SendAsync(
            client,
            "pull_request",
            PullRequestPayload,
            WebhookSignature.Compute(PullRequestPayload, TestApiFactory.WebhookSecret));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    [Fact]
    public async Task PullRequest_WhenDisabled_ReturnsServiceUnavailable()
    {
        using var factory = new TestApiFactory(new FakeChatClient(), githubEnabled: false);
        using var client = factory.CreateClient();

        var response = await SendAsync(
            client,
            "pull_request",
            PullRequestPayload,
            WebhookSignature.Compute(PullRequestPayload, TestApiFactory.WebhookSecret));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task UnknownEvent_IsAcknowledgedAndIgnored()
    {
        using var factory = new TestApiFactory(new FakeChatClient(), githubEnabled: true);
        using var client = factory.CreateClient();

        var response = await SendAsync(
            client,
            "issues",
            """{ "action": "opened" }""",
            WebhookSignature.Compute("""{ "action": "opened" }""", TestApiFactory.WebhookSecret));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void Signature_RoundTripsWithCompute()
    {
        var signature = WebhookSignature.Compute(PingPayload, TestApiFactory.WebhookSecret);

        Assert.StartsWith("sha256=", signature, StringComparison.Ordinal);
        Assert.True(WebhookSignature.IsValid(PingPayload, signature, TestApiFactory.WebhookSecret));
        Assert.False(WebhookSignature.IsValid(PingPayload + " ", signature, TestApiFactory.WebhookSecret));
        Assert.False(WebhookSignature.IsValid(PingPayload, signature, "another-secret"));
        Assert.False(WebhookSignature.IsValid(PingPayload, "sha256=zz", TestApiFactory.WebhookSecret));
    }

    private static Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        string eventName,
        string payload,
        string? signature)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/github")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };

        request.Headers.Add("X-GitHub-Event", eventName);

        if (signature is not null)
        {
            request.Headers.Add("X-Hub-Signature-256", signature);
        }

        return client.SendAsync(request, CancellationToken.None);
    }
}
