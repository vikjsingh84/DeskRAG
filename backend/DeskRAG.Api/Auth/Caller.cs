using System.Security.Claims;
using DeskRAG.Api.Rag;

namespace DeskRAG.Api.Auth;

/// <summary>
/// Who is calling. Anonymous callers are customers (public tier). Staff roles come only from a validated
/// bearer token, never from anything the browser can set directly.
/// </summary>
public sealed record Caller(string Subject, string DisplayName, string Role, bool IsAuthenticated)
{
    public static readonly Caller Anonymous = new("anonymous", "Customer", AccessRoles.Public, false);

    public bool IsStaff => Role is AccessRoles.SupportAgent or AccessRoles.HrAdmin;

    public IReadOnlyList<string> Scope => AccessRoles.ScopeFor(Role);

    /// <summary>Audit/actor label: the subject for staff, a coarse label for anonymous customers.</summary>
    public string Actor => IsAuthenticated ? Subject : "anonymous";

    public static Caller From(ClaimsPrincipal user, string roleClaim)
    {
        if (user.Identity?.IsAuthenticated != true) return Anonymous;

        var subject = user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unknown";
        var name = user.FindFirstValue("name") ?? user.FindFirstValue("preferred_username") ?? subject;
        // A token without a recognised role is still a valid identity, but gets least privilege.
        var role = user.FindAll(roleClaim).Select(c => AccessRoles.TryNormalize(c.Value, out var r) ? r : null)
            .Where(r => r is not null)
            .OrderByDescending(r => AccessRoles.All.IndexOf(r!))
            .FirstOrDefault() ?? AccessRoles.Public;
        return new Caller(subject, name, role, true);
    }
}

public static class CallerExtensions
{
    public static Caller GetCaller(this HttpContext context) =>
        context.Items.TryGetValue(typeof(Caller), out var cached) && cached is Caller caller
            ? caller
            : Caller.Anonymous;
}

file static class ListExtensions
{
    public static int IndexOf(this IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++) if (list[i] == value) return i;
        return -1;
    }
}
