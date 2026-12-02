using DeskRAG.Api.Ai;
using Microsoft.AspNetCore.Diagnostics;

namespace DeskRAG.Api.Endpoints;

/// <summary>
/// Turns <see cref="AiServiceException"/> into a ProblemDetails response. Clients get a generic, user-facing message;
/// the endpoint, model and configuration hint are only written to the server log.
/// </summary>
public sealed class AiExceptionHandler(IProblemDetailsService problemDetails, ILogger<AiExceptionHandler> logger) : IExceptionHandler
{
    public sealed record PublicProblem(string Code, string Title, string Detail);

    /// <summary>What the client may see: whether to retry, never which service failed or where it runs.</summary>
    public static PublicProblem PublicView(AiServiceException ex) => ex.StatusCode switch
    {
        StatusCodes.Status504GatewayTimeout => new("assistant_timeout", "The assistant took too long to respond",
            "Please try again in a moment."),
        StatusCodes.Status503ServiceUnavailable => new("assistant_unavailable", "The assistant is temporarily unavailable",
            "Please try again shortly, or hand the question to a support agent."),
        _ => new("assistant_error", "The assistant could not answer right now",
            "Please try again, or hand the question to a support agent."),
    };

    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        if (exception is not AiServiceException ai) return false;

        logger.LogWarning("{Code} ({Component} at {Endpoint}): {Detail} Hint: {Hint}", ai.Code, ai.Component, ai.Endpoint, ai.Message, ai.Hint);
        var view = PublicView(ai);
        context.Response.StatusCode = ai.StatusCode;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails =
            {
                Status = ai.StatusCode,
                Title = view.Title,
                Detail = view.Detail,
                Type = $"https://deskrag.local/errors/{view.Code}",
                Extensions = { ["code"] = view.Code },
            },
        });
    }
}