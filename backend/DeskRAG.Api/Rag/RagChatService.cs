using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using DeskRAG.Api.Ai;
using DeskRAG.Api.Auth;
using DeskRAG.Api.Data;
using DeskRAG.Api.Options;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Rag;

public sealed partial class RagChatService(
    RetrievalService retrieval,
    ChatClientResolver resolver,
    ConversationRepository conversations,
    IOptions<AiProvidersOptions> providers,
    IOptions<RagOptions> ragOptions,
    IOptions<AssistantOptions> assistant,
    ILogger<RagChatService> logger)
{
    public const string DeclineMessage =
        "I don't have enough verified information in the knowledge base available to your role to answer that, " +
        "so I won't guess. A human support agent can pick this up for you.";

    /// <summary>Answers in one response (used by <c>POST /api/chat</c>).</summary>
    public async Task<ChatAnswer> AnswerAsync(Caller caller, string question, string? conversationId, CancellationToken ct)
    {
        await foreach (var e in StreamAsync(caller, question, conversationId, stream: false, ct))
            if (e.Answer is not null) return e.Answer;
        throw new InvalidOperationException("The chat pipeline finished without an answer.");
    }

    /// <summary>
    /// The full pipeline as a sequence of events. Everything that can fail because of configuration or retrieval
    /// happens before the first event, so callers can still return a normal error response at that point.
    /// </summary>
    public async IAsyncEnumerable<ChatStreamEvent> StreamAsync(
        Caller caller, string question, string? conversationId, bool stream,
        [EnumeratorCancellation] CancellationToken ct)
    {
        // One configured chat endpoint answers every question; which one is a deployment detail the client never sees.
        var mode = ModelModes.Active(providers.Value);
        using var activity = DeskRagTelemetry.Source.StartActivity("rag.answer");
        activity?.SetTag("deskrag.mode", mode);
        activity?.SetTag("deskrag.role", caller.Role);

        var scope = caller.Scope;
        var owner = caller.Actor;
        var o = ragOptions.Value;

        // Server-side history, bound to this caller and role. Anything else starts a fresh conversation.
        IReadOnlyList<StoredMessage> history = [];
        if (!string.IsNullOrWhiteSpace(conversationId) && conversationId.Length <= 64)
        {
            var stored = await conversations.GetHistoryAsync(conversationId, owner, caller.Role, Math.Max(0, o.MaxHistoryMessages), ct);
            if (stored is null) conversationId = null;
            else history = stored;
        }
        conversationId ??= ConversationRepository.NewId();

        RetrievalResult result;
        using (DeskRagTelemetry.Source.StartActivity("rag.retrieve"))
            result = await retrieval.RetrieveAsync(question, scope, ct);
        DeskRagTelemetry.RecordRetrieval(result.ElapsedMs, result.Passing.Count);

        logger.LogDebug("Retrieval: {Candidates} candidates, {Passed} passed, top similarity {Top}, {Ms} ms, {Pending} chunks pending",
            result.CandidateCount, result.Passing.Count, result.TopSimilarity, result.ElapsedMs, result.PendingEmbeddings);
        var nearMisses = ToCitations(result.NearMisses, cited: null);

        // Gate 1: nothing relevant in scope, so the LLM is never called.
        if (result.Passing.Count == 0)
        {
            var declined = new ChatAnswer(NewId(), conversationId, DeclineMessage, true, HandoffReasons.NoRelevantSources,
                caller.Role, [], nearMisses);
            await conversations.AppendExchangeAsync(conversationId, owner, caller.Role, question, declined.Answer, grounded: false, ct);
            DeskRagTelemetry.RecordChat(mode, HandoffReasons.NoRelevantSources);
            yield return new ChatStreamEvent("meta", Meta: new ChatStreamMeta(conversationId, []));
            yield return new ChatStreamEvent("done", Answer: declined);
            yield break;
        }

        var resolved = resolver.Resolve(mode);
        if (mode == ModelModes.Frontier && string.IsNullOrWhiteSpace(resolved.Endpoint.ApiKey))
            throw AiErrorDescriber.NotConfigured(mode, resolved.Endpoint, "ApiKey");

        var messages = BuildMessages(question, history, result.Passing, assistant.Value.ProductName);
        var options = new ChatOptions
        {
            Temperature = resolved.Endpoint.Temperature,
            MaxOutputTokens = resolved.Endpoint.MaxOutputTokens,
        };

        yield return new ChatStreamEvent("meta", Meta: new ChatStreamMeta(conversationId, ToCitations(result.Passing, cited: null)));

        using var generate = DeskRagTelemetry.Source.StartActivity("rag.generate");
        var sw = Stopwatch.StartNew();
        var raw = new StringBuilder();
        string? modelId = null;
        UsageDetails? usage = null;

        if (stream)
        {
            var shown = "";
            await using var updates = Guard(resolved.Client.GetStreamingResponseAsync(messages, options, ct), mode, resolved.Endpoint, ct)
                .GetAsyncEnumerator(ct);
            while (await updates.MoveNextAsync())
            {
                var update = updates.Current;
                modelId ??= update.ModelId;
                foreach (var content in update.Contents)
                    if (content is UsageContent u) usage = u.Details;
                if (string.IsNullOrEmpty(update.Text)) continue;

                raw.Append(update.Text);
                var visible = GroundedPrompt.StreamingView(raw.ToString());
                if (visible == shown) continue;
                yield return visible.StartsWith(shown, StringComparison.Ordinal)
                    ? ChatStreamEvent.Delta(visible[shown.Length..])
                    : ChatStreamEvent.Replace(visible);
                shown = visible;
            }
        }
        else
        {
            ChatResponse response;
            try
            {
                response = await resolved.Client.GetResponseAsync(messages, options, ct);
            }
            catch (Exception ex) when (ex is not AiServiceException && !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "{Mode} chat endpoint failed", mode);
                throw AiErrorDescriber.Describe(ex, mode, resolved.Endpoint);
            }
            raw.Append(response.Text);
            modelId = response.ModelId;
            usage = response.Usage;
        }
        sw.Stop();
        DeskRagTelemetry.RecordGeneration(mode, sw.Elapsed.TotalMilliseconds, usage?.InputTokenCount, usage?.OutputTokenCount);
        logger.LogDebug("Generation: {Model} in {Ms} ms, {Input} input / {Output} output tokens",
            modelId ?? resolved.Endpoint.Model, sw.ElapsedMilliseconds, usage?.InputTokenCount, usage?.OutputTokenCount);

        // Gate 2: grounding checks on the complete model output.
        var parsed = AnswerParser.Parse(raw.ToString(), result.Passing.Count);
        string answer;
        string? handoffReason;
        if (parsed.Declined)
        {
            answer = DeclineMessage;
            handoffReason = HandoffReasons.ModelDeclined;
        }
        else if (parsed.CitedNumbers.Count == 0)
        {
            answer = parsed.Text.Length > 0 ? parsed.Text : DeclineMessage;
            handoffReason = HandoffReasons.UncitedAnswer;
        }
        else
        {
            answer = parsed.Text;
            handoffReason = parsed.Partial ? HandoffReasons.PartialAnswer : null;
        }

        var final = new ChatAnswer(
            NewId(), conversationId, answer, handoffReason is not null, handoffReason, caller.Role,
            ToCitations(result.Passing, parsed.Declined ? new HashSet<int>() : parsed.CitedNumbers),
            nearMisses);

        await conversations.AppendExchangeAsync(conversationId, owner, caller.Role, question, answer,
            grounded: handoffReason is null or HandoffReasons.PartialAnswer, CancellationToken.None);
        DeskRagTelemetry.RecordChat(mode, handoffReason ?? "answered");
        yield return new ChatStreamEvent("done", Answer: final);
    }

    /// <summary>Maps transport failures inside a streaming response to the same actionable errors as non-streaming calls.</summary>
    private async IAsyncEnumerable<ChatResponseUpdate> Guard(
        IAsyncEnumerable<ChatResponseUpdate> source, string mode, AiEndpointOptions endpoint,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using var e = source.GetAsyncEnumerator(ct);
        while (true)
        {
            ChatResponseUpdate current;
            try
            {
                if (!await e.MoveNextAsync()) yield break;
                current = e.Current;
            }
            catch (Exception ex) when (ex is not AiServiceException && !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "{Mode} chat endpoint failed while streaming", mode);
                throw AiErrorDescriber.Describe(ex, mode, endpoint);
            }
            yield return current;
        }
    }

    private static List<ChatMessage> BuildMessages(
        string question, IReadOnlyList<StoredMessage> history, IReadOnlyList<RetrievedChunk> sources, string productName)
    {
        var messages = new List<ChatMessage> { new(ChatRole.System, GroundedPrompt.BuildSystemPrompt(sources, productName)) };

        // Recent turns give conversational continuity. Declined answers add nothing, and citation numbers
        // in earlier answers refer to older source lists, so both are left out.
        foreach (var turn in history)
        {
            if (turn.Role == "assistant" && !turn.Grounded) continue;
            var content = CitationMarker().Replace(turn.Content, "");
            if (content.Length > 2000) content = content[..2000];
            messages.Add(new ChatMessage(turn.Role == "assistant" ? ChatRole.Assistant : ChatRole.User, content));
        }

        messages.Add(new ChatMessage(ChatRole.User, question));
        return messages;
    }

    private static List<CitationDto> ToCitations(IReadOnlyList<RetrievedChunk> chunks, IReadOnlySet<int>? cited) =>
        chunks.Select((r, i) => new CitationDto(
            i + 1, r.Chunk.Id, r.Chunk.DocumentId, r.Chunk.DocTitle, r.Chunk.SourceType, r.Chunk.PageOrTicketId,
            r.Chunk.AccessRole, cited?.Contains(i + 1) ?? false, r.Chunk.RawText,
            r.Chunk.SourceUrl))
        .ToList();

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];

    [GeneratedRegex(@"\[\d+\]")]
    private static partial Regex CitationMarker();
}
