using System.ComponentModel.DataAnnotations;
using DeskRAG.Api.Ai;
using DeskRAG.Api.Auth;
using DeskRAG.Api.Data;
using DeskRAG.Api.Rag;

namespace DeskRAG.Api.Endpoints;

public sealed record EscalationRequest(string? Question, string? Mode, string? Reason, string? ContactEmail, string? Notes);

public static class EscalationEndpoints
{
    public static RouteGroupBuilder MapEscalationEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/escalations", CreateAsync).RequireRateLimiting(RateLimiting.Escalate).WithSummary("Hand a question off to a human agent.");
        api.MapGet("/escalations", ListAsync).WithSummary("Recent escalations (staff). Contact details are visible to admins only.");
        api.MapDelete("/escalations/{ticketId}", DeleteAsync).WithSummary("Erase an escalation and its contact details (admins).");
        api.MapGet("/audit", AuditAsync).WithSummary("Knowledge-base and personal-data audit trail (admins).");
        return api;
    }

    private static async Task<IResult> CreateAsync(
        EscalationRequest request, HttpContext http, EscalationRepository repo, AuditRepository audit, CancellationToken ct)
    {
        var caller = http.GetCaller();
        var errors = new Dictionary<string, string[]>();
        var question = request.Question?.Trim() ?? "";
        if (question.Length == 0) errors["question"] = ["A question is required."];
        else if (question.Length > 4000) errors["question"] = ["Questions are limited to 4000 characters."];
        var email = string.IsNullOrWhiteSpace(request.ContactEmail) ? null : request.ContactEmail.Trim();
        if (email is not null && (email.Length > 254 || !new EmailAddressAttribute().IsValid(email))) errors["contactEmail"] = ["Enter a valid email address."];
        string? mode = null;
        if (request.Mode is not null && !ModelModes.TryNormalize(request.Mode, out mode)) errors["mode"] = ["Mode must be 'frontier' or 'private'."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        var escalation = await repo.CreateAsync(new NewEscalation(
            question, caller.Role, mode, Clip(request.Reason, 100), email, Clip(request.Notes, 2000)), ct);
        await audit.WriteAsync(caller.Actor, caller.Role, AuditActions.EscalationCreate, escalation.TicketId,
            email is null ? "no contact details" : "contact email stored", ct);
        DeskRagTelemetry.RecordEscalation(escalation.Reason);
        return Results.Created($"/api/escalations/{escalation.TicketId}", escalation);
    }

    private static async Task<IResult> ListAsync(HttpContext http, EscalationRepository repo, CancellationToken ct)
    {
        var caller = http.GetCaller();
        if (!caller.IsStaff) return Problems.Forbidden("Only support agents and admins can list escalations.");
        var items = await repo.ListAsync(50, ct);
        // Least privilege for personal data: agents see that a contact exists, admins see the address.
        return Results.Ok(caller.Role == AccessRoles.HrAdmin ? items : items.Select(e => e with { ContactEmail = Mask(e.ContactEmail) }));
    }

    private static async Task<IResult> DeleteAsync(string ticketId, HttpContext http, EscalationRepository repo, AuditRepository audit, CancellationToken ct)
    {
        var caller = http.GetCaller();
        if (caller.Role != AccessRoles.HrAdmin) return Problems.Forbidden("Only admins can erase escalations.");
        if (!await repo.DeleteAsync(ticketId, ct)) return Problems.NotFound("Escalation");
        await audit.WriteAsync(caller.Actor, caller.Role, AuditActions.EscalationDelete, ticketId, "erased on request", ct);
        return Results.NoContent();
    }

    private static async Task<IResult> AuditAsync(HttpContext http, AuditRepository audit, CancellationToken ct)
    {
        var caller = http.GetCaller();
        if (caller.Role != AccessRoles.HrAdmin) return Problems.Forbidden("Only admins can read the audit trail.");
        return Results.Ok(await audit.ListAsync(200, ct));
    }

    public static string? Mask(string? email)
    {
        if (string.IsNullOrEmpty(email)) return email;
        var at = email.IndexOf('@');
        return at <= 0 ? "***" : $"{email[0]}***{email[at..]}";
    }

    private static string? Clip(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim() is var t && t.Length > max ? t[..max] : s.Trim();
}
