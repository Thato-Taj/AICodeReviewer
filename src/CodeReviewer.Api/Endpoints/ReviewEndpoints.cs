using System.ComponentModel.DataAnnotations;
using CodeReviewer.Api.Models;
using CodeReviewer.Api.Services;

namespace CodeReviewer.Api.Endpoints;

public static class ReviewEndpoints
{
    public const string PolicyName = "ApiKey";
    public const string RateLimitPolicy = "review";

    public static IEndpointRouteBuilder MapReviewEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/review", HandleReviewAsync)
            .RequireAuthorization(PolicyName)
            .RequireRateLimiting(RateLimitPolicy)
            .WithTags("Review")
            .WithName("ReviewCode")
            .Produces<CodeReviewResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static async Task<IResult> HandleReviewAsync(
        CodeReviewRequest request,
        ICodeReviewService reviewService,
        CancellationToken cancellationToken)
    {
        var errors = Validate(request);

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        try
        {
            var response = await reviewService.ReviewAsync(request, cancellationToken).ConfigureAwait(false);
            return Results.Ok(response);
        }
        catch (CodeReviewException ex)
        {
            return Results.Problem(
                title: "The review could not be completed.",
                detail: ex.Message,
                statusCode: StatusCodes.Status502BadGateway);
        }
        catch (CodeReviewUnavailableException ex)
        {
            return Results.Problem(
                title: "The review service is not configured.",
                detail: ex.Message,
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static Dictionary<string, string[]> Validate(CodeReviewRequest request)
    {
        var results = new List<ValidationResult>();

        if (Validator.TryValidateObject(request, new ValidationContext(request), results, validateAllProperties: true))
        {
            return [];
        }

        return results
            .SelectMany(result => result.MemberNames.DefaultIfEmpty(string.Empty)
                .Select(member => (Member: member, Message: result.ErrorMessage ?? "Invalid value.")))
            .GroupBy(item => item.Member, item => item.Message)
            .ToDictionary(group => group.Key, group => group.ToArray());
    }
}
