using System.Text;
using System.Text.Json;
using DeskRAG.Api.Ai;
using DeskRAG.Api.Data;
using DeskRAG.Api.Ingestion;
using DeskRAG.Api.Options;
using DeskRAG.Api.Rag;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Seed;

public sealed record ResolvedTicket(
    string TicketId, string Subject, string Product, string Firmware, string CustomerIssue,
    string RootCause, string Resolution, string ResolvedBy, string ResolvedOn, string[] Tags);

/// <summary>Populates an empty database with the AeroHub Pro X1 sample knowledge base.</summary>
public sealed class SeedService(
    DocumentRepository documents,
    IngestionService ingestion,
    ILogger<SeedService> logger)
{
    public async Task<bool> SeedIfEmptyAsync(CancellationToken ct)
    {
        if (await documents.AnyAsync(ct)) return false;

        logger.LogInformation("Empty knowledge base: loading the AeroHub Pro X1 sample data");

        // After the first embedding failure, store the remaining chunks unembedded; the backfill picks them up later.
        var embed = true;

        foreach (var spec in SeedContent.AllDocuments)
        {
            // Sections become pages cited by heading, exactly like an article imported from a URL.
            var pages = spec.Sections.Select(s => new SourcePage(s.Heading, SeedContent.ToText(s))).ToList();
            var result = await ingestion.IngestAsync(
                new IngestionRequest(spec.Title, spec.FileName, spec.SourceType, spec.AccessRole, "seed", pages),
                IngestionService.HashOf(pages), embed, ct);
            embed &= result.Embedded;
        }

        var ticketsPath = Path.Combine(AppContext.BaseDirectory, "Seed", "resolved_tickets.json");
        var ticketsJson = await File.ReadAllTextAsync(ticketsPath, ct);
        var tickets = JsonSerializer.Deserialize<List<ResolvedTicket>>(ticketsJson, JsonSerializerOptions.Web) ?? [];

        foreach (var ticket in tickets)
        {
            var pages = new List<SourcePage> { new(ticket.TicketId, FormatTicket(ticket)) };
            var result = await ingestion.IngestAsync(
                new IngestionRequest(ticket.Subject, "resolved_tickets.json", SourceTypes.ResolvedTicket, AccessRoles.Public, "seed", pages),
                IngestionService.HashOf(pages), embed, ct);
            embed &= result.Embedded;
        }

        logger.LogInformation("Seeded {Documents} documents and {Tickets} resolved tickets", SeedContent.AllDocuments.Count, tickets.Count);
        if (!embed)
            logger.LogWarning("Embeddings endpoint was unavailable during seeding; chunks will be embedded in the background once it is reachable.");
        return true;
    }

    public static string FormatTicket(ResolvedTicket t)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Resolved Ticket #{t.TicketId}: {t.Subject}");
        sb.AppendLine($"Product: {t.Product} · Firmware: {t.Firmware} · Status: Resolved on {t.ResolvedOn} by {t.ResolvedBy}");
        sb.AppendLine();
        sb.AppendLine($"Customer issue: {t.CustomerIssue}");
        sb.AppendLine();
        sb.AppendLine($"Root cause: {t.RootCause}");
        sb.AppendLine();
        sb.AppendLine($"Resolution: {t.Resolution}");
        sb.AppendLine();
        sb.Append($"Tags: {string.Join(", ", t.Tags)}");
        return sb.ToString();
    }

}

/// <summary>
/// Applies migrations and (when enabled) seeds an empty database before the server accepts requests.
/// Pending embeddings are handled afterwards by the background worker, so startup never waits on a model endpoint
/// beyond seeding.
/// </summary>
public sealed class StartupInitializer(IServiceProvider services, IOptions<StorageOptions> storage) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        await services.GetRequiredService<DatabaseInitializer>().InitializeAsync(ct);

        if (storage.Value.SeedOnStartup)
            await services.GetRequiredService<SeedService>().SeedIfEmptyAsync(ct);

        services.GetRequiredService<EmbeddingBackfillService>().Signal();
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
