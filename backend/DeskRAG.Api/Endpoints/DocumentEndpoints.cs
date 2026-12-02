using DeskRAG.Api.Auth;
using DeskRAG.Api.Data;
using DeskRAG.Api.Ingestion;
using DeskRAG.Api.Options;
using DeskRAG.Api.Rag;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Endpoints;

public sealed record DocumentListItem(
    long Id, string? Title, string SourceType, string AccessRole, string Origin, int PageCount, int ChunkCount,
    int PendingEmbeddings, bool Locked, string CreatedAt, string Status, bool CanReview, bool CanDelete,
    string? SourceUrl = null);

public sealed record DocumentListResponse(
    string Role, string RoleLabel, IReadOnlyList<string> RoleScope, int AccessibleCount, int TotalCount,
    int AwaitingReview, IReadOnlyList<DocumentListItem> Documents);

public sealed record UrlImportRequest(string? Url, string? SourceType, string? AccessRole);

/// <param name="Outcome">created, updated or unchanged.</param>
public sealed record UrlImportResponse(
    long DocumentId, string Title, string SourceUrl, string SourceType, string AccessRole, int PageCount, int ChunkCount,
    string Outcome, string Status, string? Note);

/// <summary>One section of an imported article. Sections become the document's pages and are cited by heading.</summary>
public sealed record ImportSection(string? Heading, string? Text);

/// <summary>A web article to add or refresh. <c>SourceUrl</c> identifies it: importing the same URL again replaces it.</summary>
public sealed record ImportDocument(
    string? Title, string? SourceUrl, string? SourceType, string? AccessRole, IReadOnlyList<ImportSection>? Sections);

public sealed record ImportRequest(IReadOnlyList<ImportDocument>? Documents);

/// <param name="Outcome">created, updated, unchanged or failed.</param>
public sealed record ImportItemResult(
    string? SourceUrl, string Outcome, long? DocumentId, int ChunkCount, bool Embedded, string? Error);

public sealed record ImportResponse(
    int Created, int Updated, int Unchanged, int Failed, int Chunks, string? EmbeddingWarning,
    IReadOnlyList<ImportItemResult> Results);

public static class DocumentEndpoints
{
    public static RouteGroupBuilder MapDocumentEndpoints(this RouteGroupBuilder api)
    {
        var docs = api.MapGroup("/documents");
        docs.MapGet("/", ListAsync).WithSummary("List the knowledge base; restricted documents are shown locked with redacted titles.");
        docs.MapPost("/import-url", ImportUrlAsync).RequireRateLimiting(RateLimiting.Upload)
            .WithSummary("Fetch a web page, split it at its headings and add it to the knowledge base. Customer additions wait for staff review.");
        docs.MapPost("/import", ImportAsync).RequireRateLimiting(RateLimiting.Upload)
            .WithSummary("Add or refresh structured articles (e.g. an exported help center), keyed by source URL (staff).");
        docs.MapPost("/{id:long}/approve", ApproveAsync).WithSummary("Publish a pending upload (staff).");
        docs.MapPost("/{id:long}/reject", RejectAsync).WithSummary("Discard a pending upload (staff).");
        docs.MapDelete("/{id:long}", DeleteAsync).WithSummary("Remove an uploaded document (staff).");
        docs.MapGet("/chunks/{chunkId:long}/context", ChunkContextAsync).WithSummary("Full page text around a cited chunk (role-scoped).");
        return api;
    }

    private static async Task<IResult> ListAsync(HttpContext http, DocumentRepository repo, CancellationToken ct)
    {
        var caller = http.GetCaller();
        var scope = caller.Scope;
        var all = await repo.ListAsync(ct);

        var items = all
            // Pending uploads are visible only to reviewers who could approve them; customers never see other
            // customers' submissions.
            .Where(d => d.Status == DocumentStatus.Approved || (caller.IsStaff && scope.Contains(d.AccessRole)))
            .Select(d =>
            {
                var locked = !scope.Contains(d.AccessRole);
                var reviewable = caller.IsStaff && !locked;
                // Restricted titles are redacted so the existence of e.g. HR documents does not leak their subject.
                return new DocumentListItem(d.Id, locked ? null : d.Title, d.SourceType, d.AccessRole, d.Origin,
                    d.PageCount, locked ? 0 : d.ChunkCount, locked ? 0 : d.PendingEmbeddings, locked, d.CreatedAt, d.Status,
                    CanReview: reviewable && d.Status == DocumentStatus.Pending,
                    CanDelete: reviewable && d.Origin == "upload",
                    SourceUrl: locked ? null : d.SourceUrl);
            }).ToList();

        return Results.Ok(new DocumentListResponse(caller.Role, AccessRoles.DisplayName(caller.Role), scope,
            items.Count(i => !i.Locked && i.Status == DocumentStatus.Approved), items.Count(i => i.Status == DocumentStatus.Approved),
            items.Count(i => i.CanReview), items));
    }

    private static async Task<IResult> ImportUrlAsync(
        UrlImportRequest request, HttpContext http, WebPageImporter importer, IngestionService ingestion, DocumentRepository repo,
        AuditRepository audit, IOptions<GovernanceOptions> governance, CancellationToken ct)
    {
        var caller = http.GetCaller();
        var errors = new Dictionary<string, string[]>();
        var raw = (request.Url ?? "").Trim();
        if (raw.Length > 0 && !raw.Contains("://", StringComparison.Ordinal)) raw = "https://" + raw;
        if (raw.Length == 0 || raw.Length > 2048 || !Uri.TryCreate(raw, UriKind.Absolute, out var url)
            || (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp) || url.UserInfo.Length > 0)
        {
            errors["url"] = ["Enter a web address that starts with http:// or https://."];
            url = null;
        }
        var sourceType = string.IsNullOrWhiteSpace(request.SourceType) ? SourceTypes.Manual : request.SourceType.Trim();
        var accessRole = string.IsNullOrWhiteSpace(request.AccessRole) ? AccessRoles.Public : request.AccessRole;
        if (!AccessRoles.TryNormalize(accessRole, out accessRole)) errors["accessRole"] = [$"Must be one of: {string.Join(", ", AccessRoles.All)}."];
        if (!SourceTypes.IsValid(sourceType)) errors["sourceType"] = [$"Must be one of: {string.Join(", ", SourceTypes.All)}."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        // A caller can only publish into tiers they can read themselves.
        if (!caller.Scope.Contains(accessRole))
            return Problems.Forbidden($"The {AccessRoles.DisplayName(caller.Role)} role cannot add pages to the '{accessRole}' tier.");

        WebArticle article;
        try
        {
            article = await importer.FetchAsync(url!, ct);
        }
        catch (WebPageFetchException ex)
        {
            DeskRagTelemetry.RecordUpload("unreachable");
            return Problems.Create(StatusCodes.Status422UnprocessableEntity, "page_unavailable", "Could not read the page", ex.Message);
        }

        var (prepared, error) = PrepareImport(new ImportDocument(article.Title, article.SourceUrl, sourceType, accessRole,
            article.Sections.Select(s => new ImportSection(s.Heading, s.Text)).ToList()), caller);
        if (prepared is not { } doc)
        {
            DeskRagTelemetry.RecordUpload("no_text");
            return Problems.Create(StatusCodes.Status422UnprocessableEntity, "no_text", "No readable text",
                error == "The article has no text." ? "No article text was found on that page." : error!);
        }

        var hash = IngestionService.HashOf(doc.Pages.Prepend(new SourcePage("title", doc.Title)));
        var existing = await repo.FindBySourceUrlAsync(doc.Url, ct);
        if (existing is { } same && same.ContentHash == hash && same.AccessRole == doc.AccessRole)
        {
            DeskRagTelemetry.RecordUpload("unchanged");
            var current = await repo.GetAsync(same.Id, ct);
            return Results.Ok(new UrlImportResponse(same.Id, current?.Title ?? doc.Title, doc.Url, sourceType, accessRole,
                current?.PageCount ?? doc.Pages.Count, current?.ChunkCount ?? 0, "unchanged", current?.Status ?? DocumentStatus.Approved, null));
        }
        // Only staff may replace a page that is already in the knowledge base.
        if (existing is not null && !caller.IsStaff)
        {
            DeskRagTelemetry.RecordUpload("duplicate");
            return Problems.Create(StatusCodes.Status409Conflict, "duplicate_document", "Already in the knowledge base",
                "This page has already been added. A support agent can refresh it.");
        }

        var status = governance.Value.RolesRequiringReview.Contains(caller.Role) ? DocumentStatus.Pending : DocumentStatus.Approved;
        // Ingest the new version before removing the old one, so the page never disappears from answers.
        var result = await ingestion.IngestAsync(
            new IngestionRequest(doc.Title, null, doc.SourceType, doc.AccessRole, "upload", doc.Pages, status, caller.Actor, doc.Url),
            hash, tryEmbed: true, ct);
        if (existing is { } old) await repo.DeleteAsync(old.Id, ct);

        var outcome = existing is null ? "created" : "updated";
        await audit.WriteAsync(caller.Actor, caller.Role, AuditActions.Import, $"document:{result.DocumentId}",
            $"{outcome} {accessRole}/{sourceType}, {result.ChunkCount} chunks, {status}, {doc.Url}", ct);
        DeskRagTelemetry.RecordUpload(status);

        return Results.Ok(new UrlImportResponse(result.DocumentId, result.Title, doc.Url, sourceType, accessRole, result.PageCount,
            result.ChunkCount, outcome, status, result.Embedded ? null : PendingIndexNote));
    }

    /// <summary>Shown when a page was stored but could not be made searchable yet. Deliberately says nothing about models.</summary>
    public const string PendingIndexNote = "The page was saved and will become searchable once indexing finishes.";

    public const int MaxImportBatch = 25;
    private const int MaxImportSections = 200;
    private const int MaxImportCharacters = 1_000_000;

    private static async Task<IResult> ImportAsync(
        ImportRequest request, HttpContext http, IngestionService ingestion, DocumentRepository repo, AuditRepository audit,
        CancellationToken ct)
    {
        var caller = http.GetCaller();
        if (!caller.IsStaff) return Problems.Forbidden("Only support agents and admins can import articles.");

        var documents = request.Documents ?? [];
        if (documents.Count == 0) return Problems.Validation("documents", "Send at least one document.");
        if (documents.Count > MaxImportBatch) return Problems.Validation("documents", $"Send at most {MaxImportBatch} documents per request.");

        var results = new List<ImportItemResult>(documents.Count);
        // After the first embedding failure, store the remaining chunks unembedded; the backfill picks them up later.
        var embed = true;
        string? embeddingWarning = null;

        foreach (var item in documents)
        {
            var (prepared, error) = PrepareImport(item, caller);
            if (prepared is not { } doc)
            {
                results.Add(new ImportItemResult(item.SourceUrl, "failed", null, 0, false, error));
                continue;
            }

            // The hash covers the title and every section, so an edit anywhere in the article counts as a change.
            var hash = IngestionService.HashOf(doc.Pages.Prepend(new SourcePage("title", doc.Title)));
            var existing = await repo.FindBySourceUrlAsync(doc.Url, ct);
            if (existing is { } same && same.ContentHash == hash && same.AccessRole == doc.AccessRole)
            {
                results.Add(new ImportItemResult(doc.Url, "unchanged", same.Id, 0, true, null));
                continue;
            }

            // Ingest the new version before removing the old one, so the article never disappears from answers.
            var result = await ingestion.IngestAsync(
                new IngestionRequest(doc.Title, null, doc.SourceType, doc.AccessRole, "upload", doc.Pages,
                    DocumentStatus.Approved, caller.Actor, doc.Url),
                hash, embed, ct);
            embed &= result.Embedded;
            if (!result.Embedded) embeddingWarning ??= PendingIndexNote;
            if (existing is { } old) await repo.DeleteAsync(old.Id, ct);

            var outcome = existing is null ? "created" : "updated";
            await audit.WriteAsync(caller.Actor, caller.Role, AuditActions.Import, $"document:{result.DocumentId}",
                $"{outcome} {doc.AccessRole}/{doc.SourceType}, {result.ChunkCount} chunks, {doc.Url}", ct);
            results.Add(new ImportItemResult(doc.Url, outcome, result.DocumentId, result.ChunkCount, result.Embedded, null));
        }

        return Results.Ok(new ImportResponse(
            results.Count(r => r.Outcome == "created"), results.Count(r => r.Outcome == "updated"),
            results.Count(r => r.Outcome == "unchanged"), results.Count(r => r.Outcome == "failed"),
            results.Sum(r => r.ChunkCount), embeddingWarning, results));
    }

    private sealed record PreparedImport(string Title, string Url, string SourceType, string AccessRole, List<SourcePage> Pages);

    private static (PreparedImport? Doc, string? Error) PrepareImport(ImportDocument item, Caller caller)
    {
        var title = (item.Title ?? "").Trim();
        if (title.Length == 0) return (null, "Title is required.");
        if (title.Length > 200) title = title[..200];

        var url = (item.SourceUrl ?? "").Trim();
        if (url.Length > 2048 || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return (null, "SourceUrl must be an absolute http(s) URL.");

        var sourceType = string.IsNullOrWhiteSpace(item.SourceType) ? SourceTypes.Manual : item.SourceType.Trim();
        if (!SourceTypes.IsValid(sourceType)) return (null, $"SourceType must be one of: {string.Join(", ", SourceTypes.All)}.");
        var accessRole = string.IsNullOrWhiteSpace(item.AccessRole) ? AccessRoles.Public : item.AccessRole;
        if (!AccessRoles.TryNormalize(accessRole, out accessRole))
            return (null, $"AccessRole must be one of: {string.Join(", ", AccessRoles.All)}.");
        // A caller can only publish into tiers they can read themselves.
        if (!caller.Scope.Contains(accessRole))
            return (null, $"The {AccessRoles.DisplayName(caller.Role)} role cannot import into the '{accessRole}' tier.");

        var sections = (item.Sections ?? []).Where(s => !string.IsNullOrWhiteSpace(s.Text)).ToList();
        if (sections.Count == 0) return (null, "The article has no text.");
        if (sections.Count > MaxImportSections) return (null, $"Articles are limited to {MaxImportSections} sections.");
        if (sections.Sum(s => s.Text!.Length) > MaxImportCharacters) return (null, "The article is too long to import.");

        // Headings are the citation locators, so they must be unique and non-numeric (numbers are page locators).
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pages = new List<SourcePage>(sections.Count);
        foreach (var section in sections)
        {
            var heading = string.Join(' ', (section.Heading ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (heading.Length == 0) heading = "Overview";
            if (heading.Length > 120) heading = heading[..120].TrimEnd();
            if (SourceLocator.IsPageNumber(heading)) heading = $"Section {heading}";
            var unique = heading;
            for (var n = 2; !seen.Add(unique); n++) unique = $"{heading} ({n})";
            pages.Add(new SourcePage(unique, section.Text!.Trim()));
        }
        return (new PreparedImport(title, uri.AbsoluteUri, sourceType, accessRole, pages), null);
    }

    private static async Task<(DocumentSummary? Doc, IResult? Error)> ReviewableAsync(long id, Caller caller, DocumentRepository repo, CancellationToken ct)
    {
        if (!caller.IsStaff) return (null, Problems.Forbidden("Only support agents and admins can review the knowledge base."));
        var doc = await repo.GetAsync(id, ct);
        if (doc is null || !caller.Scope.Contains(doc.AccessRole)) return (null, Problems.NotFound("Document"));
        return (doc, null);
    }

    private static async Task<IResult> ApproveAsync(long id, HttpContext http, DocumentRepository repo, AuditRepository audit, CancellationToken ct)
    {
        var caller = http.GetCaller();
        var (doc, error) = await ReviewableAsync(id, caller, repo, ct);
        if (error is not null) return error;
        if (doc!.Status != DocumentStatus.Pending)
            return Problems.Create(StatusCodes.Status409Conflict, "not_pending", "Already published", "This document is not awaiting review.");

        await repo.ApproveAsync(id, caller.Actor, ct);
        await audit.WriteAsync(caller.Actor, caller.Role, AuditActions.Approve, $"document:{id}", doc.Title, ct);
        return Results.Ok(await repo.GetAsync(id, ct));
    }

    private static async Task<IResult> RejectAsync(long id, HttpContext http, DocumentRepository repo, AuditRepository audit, CancellationToken ct)
    {
        var caller = http.GetCaller();
        var (doc, error) = await ReviewableAsync(id, caller, repo, ct);
        if (error is not null) return error;
        if (doc!.Status != DocumentStatus.Pending)
            return Problems.Create(StatusCodes.Status409Conflict, "not_pending", "Already published",
                "This document is not awaiting review. Delete it instead.");

        await repo.DeleteAsync(id, ct);
        await audit.WriteAsync(caller.Actor, caller.Role, AuditActions.Reject, $"document:{id}", doc.Title, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteAsync(long id, HttpContext http, DocumentRepository repo, AuditRepository audit, CancellationToken ct)
    {
        var caller = http.GetCaller();
        var (doc, error) = await ReviewableAsync(id, caller, repo, ct);
        if (error is not null) return error;
        if (doc!.Origin != "upload")
            return Problems.Create(StatusCodes.Status409Conflict, "seed_document", "Sample documents are read-only",
                "Seed documents cannot be deleted. Recreate the database to reseed.");

        await repo.DeleteAsync(id, ct);
        await audit.WriteAsync(caller.Actor, caller.Role, AuditActions.Delete, $"document:{id}", doc.Title, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ChunkContextAsync(long chunkId, HttpContext http, DocumentRepository repo, CancellationToken ct)
    {
        var caller = http.GetCaller();
        var context = await repo.GetChunkContextAsync(chunkId, caller.Scope, includePending: caller.IsStaff, ct);
        // 404 (not 403) so out-of-scope chunk IDs are indistinguishable from missing ones.
        return context is null ? Problems.NotFound("Passage") : Results.Ok(context);
    }
}
