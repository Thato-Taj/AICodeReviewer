using CodeReviewer.Api.Services.GitHub;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CodeReviewer.Api.Tests;

/// <summary>Boots the real API with a fake chat client and a fake GitHub client.</summary>
public sealed class TestApiFactory(FakeChatClient chatClient, int permitLimit = 100, bool githubEnabled = false)
    : WebApplicationFactory<Program>
{
    public const string ApiKey = "test-api-key-0123456789abcdef0123456789";
    public const string WebhookSecret = "test-webhook-secret";
    public const string Deployment = "test-deployment";

    public FakeGitHubClient GitHubClient { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ApiAuth:ApiKey", ApiKey);
        builder.UseSetting("AzureOpenAi:Endpoint", "https://example.openai.azure.com/");
        builder.UseSetting("AzureOpenAi:Deployment", Deployment);
        builder.UseSetting("RateLimiting:PermitLimit", permitLimit.ToString());
        builder.UseSetting("Review:CacheMinutes", "0");
        builder.UseSetting("GitHub:Enabled", githubEnabled ? "true" : "false");
        builder.UseSetting("GitHub:WebhookSecret", WebhookSecret);
        builder.UseSetting("GitHub:Token", "ghp_test_token");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IChatClient>();
            services.AddSingleton<IChatClient>(chatClient);

            services.RemoveAll<IGitHubClient>();
            services.AddSingleton<IGitHubClient>(GitHubClient);
        });
    }
}
