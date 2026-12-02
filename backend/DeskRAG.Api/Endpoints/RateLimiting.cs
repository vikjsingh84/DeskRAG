using System.Globalization;
using System.Threading.RateLimiting;
using DeskRAG.Api.Auth;
using DeskRAG.Api.Options;
using Microsoft.AspNetCore.RateLimiting;

namespace DeskRAG.Api.Endpoints;

/// <summary>
/// Per-caller limits on the expensive and abusable endpoints. Signed-in staff are partitioned by subject,
/// anonymous customers by client IP (run behind a proxy with ForwardedHeaders enabled so this is the real IP).
/// </summary>
public static class RateLimiting
{
    public const string Chat = "chat";
    public const string Upload = "upload";
    public const string Escalate = "escalate";
    public const string SignIn = "sign-in";

    public static IServiceCollection AddDeskRagRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(Chat, ctx => Window(ctx, Chat, Limits(ctx).ChatPerMinute, TimeSpan.FromMinutes(1)));
            options.AddPolicy(Upload, ctx => Window(ctx, Upload, Limits(ctx).UploadsPerTenMinutes, TimeSpan.FromMinutes(10)));
            options.AddPolicy(Escalate, ctx => Window(ctx, Escalate, Limits(ctx).EscalationsPerHour, TimeSpan.FromHours(1)));
            options.AddPolicy(SignIn, ctx => Window(ctx, SignIn, Limits(ctx).SignInsPerMinute, TimeSpan.FromMinutes(1)));
            options.OnRejected = async (context, ct) =>
            {
                var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : TimeSpan.FromMinutes(1);
                var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
                context.HttpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                await Problems.Write(context.HttpContext, StatusCodes.Status429TooManyRequests, "rate_limited",
                    "Too many requests",
                    $"You've hit the limit for this action. Try again in {Describe(seconds)}.",
                    "Limits protect the shared model budget. Signed-in staff have their own allowance.");
            };
        });
        return services;
    }

    // Read per request so configuration overrides (environment, tests) apply.
    private static RateLimitOptions Limits(HttpContext ctx) =>
        ctx.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<RateLimitOptions>>().Value;

    private static RateLimitPartition<string> Window(HttpContext ctx, string policy, int permits, TimeSpan window)
    {
        var caller = ctx.GetCaller();
        var key = caller.IsAuthenticated
            ? "u:" + caller.Subject
            : "ip:" + (ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        return RateLimitPartition.GetSlidingWindowLimiter($"{policy}|{key}", _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, permits),
            Window = window,
            SegmentsPerWindow = 6,
            QueueLimit = 0,
            AutoReplenishment = true,
        });
    }

    private static string Describe(int seconds) =>
        seconds < 90 ? $"{seconds} seconds" : $"{(int)Math.Ceiling(seconds / 60.0)} minutes";
}
