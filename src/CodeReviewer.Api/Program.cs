using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Azure;
using Azure.AI.OpenAI;
using Azure.Identity;
using CodeReviewer.Api.Endpoints;
using CodeReviewer.Api.Models;
using CodeReviewer.Api.Services;
using CodeReviewer.Api.Services.GitHub;
using Microsoft.ApplicationInsights.AspNetCore.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = 5 * 1024 * 1024);

builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddMemoryCache(options => options.SizeLimit = 4096);

builder.Services.AddOptions<AzureOpenAiOptions>()
    .Bind(builder.Configuration.GetSection(AzureOpenAiOptions.SectionName))
    .ValidateDataAnnotations()
    .Validate(
        options => string.IsNullOrWhiteSpace(options.Endpoint) ||
                   (Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps),
        "AzureOpenAi:Endpoint must be an absolute https URL when set.")
    .ValidateOnStart();

builder.Services.AddOptions<ApiAuthOptions>()
    .Bind(builder.Configuration.GetSection(ApiAuthOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<ReviewOptions>()
    .Bind(builder.Configuration.GetSection(ReviewOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<RateLimitOptions>()
    .Bind(builder.Configuration.GetSection(RateLimitOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<GitHubOptions>()
    .Bind(builder.Configuration.GetSection(GitHubOptions.SectionName))
    .ValidateDataAnnotations()
    .Validate(
        options => !options.Enabled || !string.IsNullOrWhiteSpace(options.WebhookSecret),
        "GitHub:WebhookSecret is required when GitHub:Enabled is true.")
    .Validate(
        options => !options.Enabled || !string.IsNullOrWhiteSpace(options.Token),
        "GitHub:Token is required when GitHub:Enabled is true.")
    .ValidateOnStart();

builder.Services.AddSingleton<IChatClient>(services =>
{
    var aiOptions = services.GetRequiredService<IOptions<AzureOpenAiOptions>>().Value;

    if (string.IsNullOrWhiteSpace(aiOptions.Endpoint))
    {
        return new UnconfiguredChatClient(
            "AzureOpenAi:Endpoint is not configured. Set it with 'dotnet user-secrets' locally or an environment variable in Azure.");
    }

    // The Azure SDK default retry policy already applies 3 exponential-backoff attempts
    // to 429s and transient 5xx/network failures.
    var clientOptions = new AzureOpenAIClientOptions();

    AzureOpenAIClient client = string.IsNullOrWhiteSpace(aiOptions.ApiKey)
        ? new AzureOpenAIClient(new Uri(aiOptions.Endpoint), new DefaultAzureCredential(), clientOptions)
        : new AzureOpenAIClient(new Uri(aiOptions.Endpoint), new AzureKeyCredential(aiOptions.ApiKey), clientOptions);

    return client.GetChatClient(aiOptions.Deployment).AsIChatClient();
});

builder.Services.AddSingleton<DiffChunker>();
builder.Services.AddScoped<ICodeReviewService, AiCodeReviewService>();

builder.Services.AddAuthentication(ApiKeyAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.SchemeName, null);

builder.Services.AddAuthorization(authorization => authorization.AddPolicy(
    ReviewEndpoints.PolicyName,
    policy => policy
        .RequireAuthenticatedUser()
        .AddAuthenticationSchemes(ApiKeyAuthenticationHandler.SchemeName)));

builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    limiter.AddPolicy(ReviewEndpoints.RateLimitPolicy, context =>
    {
        var settings = context.RequestServices.GetRequiredService<IOptions<RateLimitOptions>>().Value;
        var apiKey = context.Request.Headers[ApiKeyAuthenticationHandler.HeaderName].ToString();

        var partition = string.IsNullOrEmpty(apiKey)
            ? context.Connection.RemoteIpAddress?.ToString() ?? "anonymous"
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey)))[..16];

        return RateLimitPartition.GetFixedWindowLimiter(partition, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = settings.PermitLimit,
            Window = TimeSpan.FromMinutes(settings.WindowMinutes),
            QueueLimit = 0,
            AutoReplenishment = true,
        });
    });
});

builder.Services.AddSingleton<IGitHubReviewQueue, GitHubReviewQueue>();
builder.Services.AddHttpClient<IGitHubClient, GitHubClient>(client =>
{
    client.BaseAddress = new Uri("https://api.github.com/");
    client.Timeout = TimeSpan.FromSeconds(100);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("ai-code-reviewer/1.0");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
}).AddStandardResilienceHandler();
builder.Services.AddHostedService<GitHubReviewWorker>();

var applicationInsightsConnectionString = builder.Configuration["ApplicationInsights:ConnectionString"];
if (!string.IsNullOrWhiteSpace(applicationInsightsConnectionString))
{
    builder.Services.AddApplicationInsightsTelemetry(options => options.ConnectionString = applicationInsightsConnectionString);
}

var app = builder.Build();

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthEndpoints();
app.MapReviewEndpoints();
app.MapGitHubWebhookEndpoints();

app.Run();

/// <summary>Entry point marker so integration tests can use WebApplicationFactory.</summary>
public partial class Program;
