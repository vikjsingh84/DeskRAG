namespace DeskRAG.Api.Rag;

/// <param name="ConversationId">
/// Returned by the previous answer. History is kept on the server, so a client cannot inject fabricated turns.
/// Omit it (or send an unknown id) to start a new conversation.
/// </param>
public sealed record ChatRequest(string? Question, string? ConversationId);

public sealed record CitationDto(
    int Number,
    long ChunkId,
    long DocumentId,
    string DocTitle,
    string SourceType,
    string PageOrTicketId,
    string AccessRole,
    bool Cited,
    string Text,
    string? SourceUrl = null);

public static class HandoffReasons
{
    /// <summary>Nothing in the role's scope was relevant enough, so no answer was generated.</summary>
    public const string NoRelevantSources = "no_relevant_sources";
    /// <summary>The LLM reported that the retrieved context does not answer the question.</summary>
    public const string ModelDeclined = "model_declined";
    /// <summary>The LLM answered part of the question and flagged the rest as unsupported.</summary>
    public const string PartialAnswer = "partial_answer";
    /// <summary>The LLM answered without citing any source, so the answer is treated as ungrounded.</summary>
    public const string UncitedAnswer = "uncited_answer";
}

public sealed record ChatAnswer(
    string Id,
    string ConversationId,
    string Answer,
    bool RequiresHandoff,
    string? HandoffReason,
    string Role,
    IReadOnlyList<CitationDto> Citations,
    IReadOnlyList<CitationDto> NearMisses);

/// <summary>
/// One line of the <c>/api/chat/stream</c> NDJSON response. <c>meta</c> arrives first (the sources), then any number of <c>delta</c> text fragments, then exactly one <c>done</c> with the final, validated
/// answer (which replaces the streamed text) or one <c>error</c>.
/// </summary>
public sealed record ChatStreamEvent(
    string Type,
    string? Text = null,
    bool? Reset = null,
    ChatStreamMeta? Meta = null,
    ChatAnswer? Answer = null,
    object? Error = null)
{
    public static ChatStreamEvent Delta(string text) => new("delta", Text: text);
    public static ChatStreamEvent Replace(string text) => new("delta", Text: text, Reset: true);
}

public sealed record ChatStreamMeta(string ConversationId, IReadOnlyList<CitationDto> Sources);
