using DeskRAG.Api.Auth;
using DeskRAG.Api.Data;
using DeskRAG.Api.Options;
using DeskRAG.Api.Rag;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Endpoints;

public sealed record LoginRequest(string? Username, string? Password);

public sealed record DemoLoginRequest(string? Role);

public sealed record SessionResponse(string AccessToken, DateTimeOffset ExpiresAt, MeResponse User);

public sealed record MeResponse(string Subject, string DisplayName, string Role, string RoleLabel, bool IsAuthenticated, bool IsStaff);

/// <summary>What the sign-in UI should offer.</summary>
public sealed record AuthConfigResponse(string Provider, bool PasswordLogin, bool DemoLogin, IReadOnlyList<DemoAccount> DemoAccounts);

public sealed record DemoAccount(string Role, string RoleLabel, string DisplayName);

public static class AuthEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth");
        auth.MapGet("/config", GetConfig).WithSummary("Sign-in options available on this deployment.");
        auth.MapGet("/me", (HttpContext http) => ToMe(http.GetCaller())).WithSummary("The current caller.");
        auth.MapPost("/login", LoginAsync).RequireRateLimiting(RateLimiting.SignIn).WithSummary("Password sign-in for staff.");
        auth.MapPost("/demo", DemoLoginAsync).RequireRateLimiting(RateLimiting.SignIn).WithSummary("One-click staff sign-in (demo deployments only).");
        return api;
    }

    private static bool IsExternal(AuthOptions o) => !string.IsNullOrWhiteSpace(o.Authority);

    private static AuthConfigResponse GetConfig(IOptions<AuthOptions> options)
    {
        var o = options.Value;
        var demo = !IsExternal(o) && o.DemoLogin;
        return new AuthConfigResponse(
            IsExternal(o) ? "external" : "local",
            !IsExternal(o) && o.Users.Count > 0,
            demo,
            demo ? [Demo(AccessRoles.SupportAgent), Demo(AccessRoles.HrAdmin)] : []);
    }

    private static DemoAccount Demo(string role) => new(role, AccessRoles.DisplayName(role), DemoName(role));

    private static string DemoName(string role) => role == AccessRoles.HrAdmin ? "Avery (HR admin demo)" : "Sam (support agent demo)";

    private static async Task<IResult> LoginAsync(
        LoginRequest request, IOptions<AuthOptions> options, TokenService tokens, AuditRepository audit, CancellationToken ct)
    {
        var o = options.Value;
        if (IsExternal(o) || o.Users.Count == 0)
            return Problems.Create(StatusCodes.Status404NotFound, "login_disabled", "Password sign-in is not enabled",
                "This deployment does not issue its own sessions.");

        var username = request.Username?.Trim() ?? "";
        var user = o.Users.FirstOrDefault(u => string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase));
        // Always run one hash verification so response time does not reveal whether the username exists.
        var ok = PasswordHasher.Verify(request.Password ?? "", user?.PasswordHash ?? DummyHash) && user is not null;
        if (!ok || !AccessRoles.TryNormalize(user!.Role, out var role))
            return Problems.Create(StatusCodes.Status401Unauthorized, "invalid_credentials", "Sign-in failed",
                "The username or password is incorrect.");

        var issued = tokens.Issue(user.Username, string.IsNullOrWhiteSpace(user.DisplayName) ? user.Username : user.DisplayName, role);
        await audit.WriteAsync(issued.Caller.Subject, role, AuditActions.SignIn, null, "password", ct);
        return Results.Ok(new SessionResponse(issued.AccessToken, issued.ExpiresAt, ToMe(issued.Caller)));
    }

    private static async Task<IResult> DemoLoginAsync(
        DemoLoginRequest request, IOptions<AuthOptions> options, TokenService tokens, AuditRepository audit, CancellationToken ct)
    {
        var o = options.Value;
        if (IsExternal(o) || !o.DemoLogin)
            return Problems.Create(StatusCodes.Status404NotFound, "login_disabled", "Demo sign-in is not enabled",
                "Demo accounts are only available on demo deployments.");
        if (!AccessRoles.TryNormalize(request.Role, out var role) || role == AccessRoles.Public)
            return Problems.Validation("role", "Choose support_agent or hr_admin.");

        var issued = tokens.Issue($"demo-{role.Replace('_', '-')}", DemoName(role), role);
        await audit.WriteAsync(issued.Caller.Subject, role, AuditActions.SignIn, null, "demo", ct);
        return Results.Ok(new SessionResponse(issued.AccessToken, issued.ExpiresAt, ToMe(issued.Caller)));
    }

    private static MeResponse ToMe(Caller c) =>
        new(c.Subject, c.DisplayName, c.Role, AccessRoles.DisplayName(c.Role), c.IsAuthenticated, c.IsStaff);

    private static readonly string DummyHash = PasswordHasher.Hash(Guid.NewGuid().ToString());
}
