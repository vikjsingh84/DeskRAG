namespace DeskRAG.Api.Rag;

public static class AccessRoles
{
    public const string Public = "public";
    public const string SupportAgent = "support_agent";
    public const string HrAdmin = "hr_admin";

    public static readonly IReadOnlyList<string> All = [Public, SupportAgent, HrAdmin];

    /// <summary>The access tiers a role may read. Applied in SQL before any vector scoring.</summary>
    public static IReadOnlyList<string> ScopeFor(string role) => role switch
    {
        Public => [Public],
        SupportAgent => [Public, SupportAgent],
        HrAdmin => [Public, SupportAgent, HrAdmin],
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown role."),
    };

    public static bool TryNormalize(string? value, out string role)
    {
        role = (value ?? "").Trim().ToLowerInvariant().Replace('-', '_') switch
        {
            "public" or "customer" => Public,
            "support_agent" or "agent" or "support" => SupportAgent,
            "hr_admin" or "hr" or "admin" => HrAdmin,
            _ => "",
        };
        return role.Length > 0;
    }

    public static string DisplayName(string role) => role switch
    {
        Public => "Customer (Public)",
        SupportAgent => "Support Agent",
        HrAdmin => "HR / Admin",
        _ => role,
    };
}

public static class SourceTypes
{
    public const string Manual = "manual";
    public const string Faq = "faq";
    public const string ResolvedTicket = "resolved_ticket";
    public const string InternalPolicy = "internal_policy";

    public static readonly IReadOnlyList<string> All = [Manual, Faq, ResolvedTicket, InternalPolicy];

    public static bool IsValid(string? value) => value is not null && All.Contains(value);
}
