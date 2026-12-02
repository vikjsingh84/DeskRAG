using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace DeskRAG.Tests.Infrastructure;

/// <summary>Records every call and replies with a queued or default grounded answer.</summary>
public sealed class FakeChatClient(string modelId) : IChatClient
{
    public const string DefaultAnswer = "Hold the WPS and Reset buttons for 15 seconds while powering on the router [1].";

    private readonly ConcurrentQueue<string> _queued = new();
    private int _callCount;

    public string ModelId { get; } = modelId;
    public int CallCount => Volatile.Read(ref _callCount);
    public IReadOnlyList<ChatMessage>? LastMessages { get; private set; }
    public string? LastSystemPrompt => LastMessages?.FirstOrDefault(m => m.Role == ChatRole.System)?.Text;

    public void Enqueue(string response) => _queued.Enqueue(response);

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _callCount);
        LastMessages = messages.ToList();
        var text = _queued.TryDequeue(out var queued) ? queued : DefaultAnswer;
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text))
        {
            ModelId = ModelId,
            Usage = new UsageDetails { InputTokenCount = 100, OutputTokenCount = 20 },
        });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // Split into small fragments, like a real server, so tests exercise incremental delivery and token splitting.
        var response = await GetResponseAsync(messages, options, cancellationToken);
        var text = response.Text;
        for (var i = 0; i < text.Length; i += 7)
            yield return new ChatResponseUpdate(ChatRole.Assistant, text.Substring(i, Math.Min(7, text.Length - i))) { ModelId = ModelId };
        yield return new ChatResponseUpdate { Contents = [new UsageContent(response.Usage!)] };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}
