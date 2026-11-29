namespace CodeReviewer.Api.Endpoints;

public sealed record HealthResponse(string Status, string Version, string Environment, DateTimeOffset UtcNow);

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health", (IHostEnvironment environment) => Results.Ok(new HealthResponse(
                "healthy",
                typeof(HealthEndpoints).Assembly.GetName().Version?.ToString() ?? "unknown",
                environment.EnvironmentName,
                DateTimeOffset.UtcNow)))
            .AllowAnonymous()
            .WithTags("Health")
            .WithName("GetHealth")
            .Produces<HealthResponse>(StatusCodes.Status200OK);

        return app;
    }
}
