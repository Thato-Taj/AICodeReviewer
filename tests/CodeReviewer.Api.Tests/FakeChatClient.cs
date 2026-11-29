using Microsoft.Extensions.AI;

namespace CodeReviewer.Api.Tests;

/// <summary>
/// Scripted <see cref="IChatClient"/> that records what the service sent and returns
/// canned JSON payloads in order.
/// </summary>
public sealed class FakeChatClient : IChatClient
{
    public const string DefaultJson = """
        {
          "summary": "Adds a helper that can dereference null.",
          "findings": [
            {
              "file": "src/A.cs",
              "startLine": 3,
              "endLine": 5,
              "severity": "High",
              "category": "Bug",
              "title": "Null dereference on helper return value",
              "explanation": "The helper may return null and the caller dereferences it immediately.",
              "suggestion": "Add a null check before use.",
              "confidence": 0.82
            }
          ]
        }
        """;

    private readonly Queue<string> _responses = new();
    private Exception? _failure;

    public int CallCount { get; private set; }

    public IReadOnlyList<ChatMessage> LastMessages { get; private set; } = [];

    public ChatOptions? LastOptions { get; private set; }

    public FakeChatClient WithResponse(string json)
    {
        _responses.Enqueue(json);
        return this;
    }

    public FakeChatClient WithFailure(Exception failure)
    {
        _failure = failure;
        return this;
    }

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        LastMessages = messages.ToArray();
        LastOptions = options;

        if (_failure is not null)
        {
            throw _failure;
        }

        var text = _responses.Count > 0 ? _responses.Dequeue() : DefaultJson;
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, text))
        {
            Usage = new UsageDetails { InputTokenCount = 120, OutputTokenCount = 45 },
        };

        return Task.FromResult(response);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Streaming is not used by the reviewer.");

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
