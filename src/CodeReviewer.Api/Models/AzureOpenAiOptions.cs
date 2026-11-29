using System.ComponentModel.DataAnnotations;

namespace CodeReviewer.Api.Models;

/// <summary>
/// Options for the Azure OpenAI / Azure AI Foundry chat deployment.
/// </summary>
public sealed class AzureOpenAiOptions
{
    public const string SectionName = "AzureOpenAi";

    /// <summary>Resource endpoint, e.g. https://my-resource.openai.azure.com/.</summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>Model deployment name, e.g. gpt-4o-mini.</summary>
    [Required]
    public string Deployment { get; set; } = string.Empty;

    /// <summary>Optional API key for local development only. Production uses Managed Identity.</summary>
    public string? ApiKey { get; set; }

    [Range(16, 16_000)]
    public int MaxOutputTokens { get; set; } = 1500;

    [Range(0d, 2d)]
    public double Temperature { get; set; } = 0.1;
}
