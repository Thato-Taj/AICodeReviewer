using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace CodeReviewer.Api.Models;

/// <summary>
/// Input for POST /api/review. Supply either a unified diff or a list of source files.
/// </summary>
public sealed class CodeReviewRequest : IValidatableObject
{
    /// <summary>Git unified diff text (output of `git diff`).</summary>
    public string? Diff { get; init; }

    /// <summary>Full source files to review instead of a diff.</summary>
    public IReadOnlyList<SourceFile>? Files { get; init; }

    /// <summary>Optional language hint, e.g. "csharp" or "python".</summary>
    [StringLength(30)]
    public string? LanguageHint { get; init; }

    /// <summary>Optional focus areas; findings are still returned for all categories.</summary>
    public IReadOnlyList<ReviewCategory>? FocusAreas { get; init; }

    /// <summary>Optional deployment override. Falls back to AzureOpenAi:Deployment.</summary>
    [StringLength(64)]
    public string? ModelDeployment { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var hasDiff = !string.IsNullOrWhiteSpace(Diff);
        var hasFiles = Files is { Count: > 0 };

        if (hasDiff == hasFiles)
        {
            yield return new ValidationResult(
                "Supply exactly one of 'diff' or a non-empty 'files' array.",
                hasDiff ? [nameof(Files)] : [nameof(Diff)]);
        }

        if (hasFiles && Files!.Any(f => string.IsNullOrWhiteSpace(f.Path)))
        {
            yield return new ValidationResult("Every entry in 'files' needs a 'path'.", [nameof(Files)]);
        }
    }
}

/// <summary>A single source file supplied for review.</summary>
/// <param name="Path">Repository-relative path.</param>
/// <param name="Content">Full file content.</param>
public sealed record SourceFile(string Path, string Content);

/// <summary>How serious a finding is.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Severity
{
    Info,
    Low,
    Medium,
    High,
    Critical,
}

/// <summary>Which class of problem a finding belongs to.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReviewCategory
{
    Bug,
    Security,
    Performance,
    EdgeCase,
    Maintainability,
}

/// <summary>A single issue reported by the reviewer.</summary>
public sealed class ReviewFinding
{
    public string File { get; init; } = string.Empty;

    public int StartLine { get; init; }

    public int EndLine { get; init; }

    public Severity Severity { get; init; }

    public ReviewCategory Category { get; init; }

    public string Title { get; init; } = string.Empty;

    public string Explanation { get; init; } = string.Empty;

    public string? Suggestion { get; init; }

    public double Confidence { get; init; }
}
