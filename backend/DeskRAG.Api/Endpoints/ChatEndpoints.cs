using System.Text.Json;
using DeskRAG.Api.Ai;
using DeskRAG.Api.Auth;
using DeskRAG.Api.Rag;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Endpoints;

public static class ChatEndpoints
{
    public const int MaxQuestionLength = 2000;

    public static RouteGroupBuilder MapChatEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/chat", AnswerAsync)
            .RequireRateLimiting(RateLimiting.Chat)
            .WithName("Chat")
            .WithSummary("Answer a question with role-scoped retrieval and inline citations.");
        api.MapPost("/chat/stream", StreamAsync)
            .RequireRateLimiting(RateLimiting.Chat)
            .WithName("ChatStream")
            .WithSummary("Same as /chat, streamed as NDJSON events: meta, delta*, then done or error.");
        return api;
    }

    private static IResult? Validate(ChatRequest request, out string question)
    {
        question = request.Question?.Trim() ?? "";
        if (question.Length == 0) return Problems.Validation("question", "A question is required.");
        if (question.Length > MaxQuestionLength) return Problems.Validation("question", $"Questions are limited to {MaxQuestionLength} characters.");
        return null;
    }

    private static async Task<IResult> AnswerAsync(ChatRequest request, HttpContext http, RagChatService chat, CancellationToken ct)
    {
        if (Validate(request, out var question) is { } invalid) return invalid;
        return Results.Ok(await chat.AnswerAsync(http.GetCaller(), question, request.ConversationId, ct));
    }

    /// <summary>
    /// Events are held back until the first text fragment (or the final answer) is ready. Any failure before that
    /// point, such as an unreachable model endpoint, becomes an ordinary ProblemDetails response with the right
    /// status code. Failures after streaming has started are sent as a final <c>error</c> event.
    /// </summary>
    private static async Task StreamAsync(
        ChatRequest request, HttpContext http, RagChatService chat, IOptions<JsonOptions> json, ILogger<RagChatService> logger)
    {
        var ct = http.RequestAborted;
        if (Validate(request, out var question) is { } invalid)
        {
            await invalid.ExecuteAsync(http);
            return;
        }

        var serializer = json.Value.SerializerOptions;
        var held = new List<ChatStreamEvent>();
        var started = false;

        await using var events = chat.StreamAsync(http.GetCaller(), question, request.ConversationId, stream: true, ct)
            .GetAsyncEnumerator(ct);
        while (true)
        {
            ChatStreamEvent current;
            try
            {
                if (!await events.MoveNextAsync()) break;
                current = events.Current;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return; // The user pressed Stop or closed the tab.
            }
            catch (AiServiceException ex) when (started)
            {
                logger.LogWarning("{Code} while streaming: {Detail}", ex.Code, ex.Message);
                var problem = AiExceptionHandler.PublicView(ex);
                await WriteAsync(http, new ChatStreamEvent("error", Error: new
                {
                    status = ex.StatusCode, title = problem.Title, detail = problem.Detail, code = problem.Code, traceId = http.TraceIdentifier,
                }), serializer, ct);
                return;
            }
            catch (Exception ex) when (started)
            {
                logger.LogError(ex, "Chat stream failed");
                await WriteAsync(http, new ChatStreamEvent("error", Error: new
                {
                    status = 500, title = "The answer could not be completed", detail = "Something went wrong while generating the answer.",
                    code = "stream_failed", traceId = http.TraceIdentifier,
                }), serializer, ct);
                return;
            }

            if (!started)
            {
                held.Add(current);
                if (current.Type == "meta") continue;

                started = true;
                http.Response.StatusCode = StatusCodes.Status200OK;
                http.Response.ContentType = "application/x-ndjson; charset=utf-8";
                http.Response.Headers.CacheControl = "no-cache, no-transform";
                http.Response.Headers["X-Accel-Buffering"] = "no"; // Ask reverse proxies not to buffer the stream.
                foreach (var e in held) await WriteAsync(http, e, serializer, ct);
                held.Clear();
                continue;
            }

            await WriteAsync(http, current, serializer, ct);
        }
    }

    private static async Task WriteAsync(HttpContext http, ChatStreamEvent e, JsonSerializerOptions options, CancellationToken ct)
    {
        await JsonSerializer.SerializeAsync(http.Response.Body, e, options, ct);
        await http.Response.Body.WriteAsync("\n"u8.ToArray(), ct);
        await http.Response.Body.FlushAsync(ct);
    }
}
