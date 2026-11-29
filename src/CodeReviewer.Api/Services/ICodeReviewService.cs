using CodeReviewer.Api.Models;

namespace CodeReviewer.Api.Services;

/// <summary>Reviews code with the configured language model.</summary>
public interface ICodeReviewService
{
    Task<CodeReviewResponse> ReviewAsync(CodeReviewRequest request, CancellationToken cancellationToken);
}

/// <summary>Raised when the model could not produce a usable review.</summary>
public sealed class CodeReviewException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>Raised when the reviewer has no usable model configuration.</summary>
public sealed class CodeReviewUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);
