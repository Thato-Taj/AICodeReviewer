using Microsoft.Extensions.AI;

namespace CodeReviewer.Api.Services;

/// <summary>
/// Stands in for the real chat client when Azure OpenAI is not configured yet. Resolution
/// succeeds (so /health and auth keep working) and the failure surfaces on the first call,
/// where it maps to 503.
/// </summary>
internal sealed class UnconfiguredChatClient(string reason) : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => throw new CodeReviewUnavailableException(reason);

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => throw new CodeReviewUnavailableException(reason);

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
