using System.Diagnostics;

namespace DeskRAG.Api.Endpoints;

/// <summary>
/// One error shape for the whole API: RFC 9457 ProblemDetails plus a stable <c>code</c>, a human <c>hint</c>
/// and the <c>traceId</c> the UI shows so a user can quote it to support.
/// </summary>
public static class Problems
{
    public static IResult Create(int status, string code, string title, string detail, string? hint = null) =>
        Results.Problem(
            title: title,
            detail: detail,
            statusCode: status,
            type: $"https://deskrag.local/errors/{code}",
            extensions: new Dictionary<string, object?> { ["code"] = code, ["hint"] = hint });

    public static IResult Forbidden(string detail) =>
        Create(StatusCodes.Status403Forbidden, "forbidden", "Not allowed for your role", detail,
            "Sign in with a staff account that has access, or ask an administrator.");

    public static IResult NotFound(string what) =>
        Create(StatusCodes.Status404NotFound, "not_found", $"{what} not found", $"The {what.ToLowerInvariant()} does not exist or is outside your access.");

    public static IResult Validation(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>Writes a problem directly to the response, for middleware that runs outside an endpoint.</summary>
    public static async Task Write(HttpContext context, int status, string code, string title, string detail, string? hint = null)
    {
        var service = context.RequestServices.GetRequiredService<IProblemDetailsService>();
        context.Response.StatusCode = status;
        await service.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails =
            {
                Status = status,
                Title = title,
                Detail = detail,
                Type = $"https://deskrag.local/errors/{code}",
                Extensions = { ["code"] = code, ["hint"] = hint },
            },
        });
    }

    /// <summary>Adds the trace id to every ProblemDetails the app produces.</summary>
    public static void AddTraceId(ProblemDetailsContext ctx) =>
        ctx.ProblemDetails.Extensions["traceId"] = Activity.Current?.TraceId.ToString() ?? ctx.HttpContext.TraceIdentifier;
}
