using System.Net;
using System.Net.Http.Json;
using DeskRAG.Api.Endpoints;
using DeskRAG.Api.Rag;
using DeskRAG.Tests.Infrastructure;

namespace DeskRAG.Tests;

public sealed class ImportTests(DeskRagFactory factory) : IClassFixture<DeskRagFactory>
{
    private const string Url = "https://help.example.test/article/42-quasar-relay-pairing";

    private static ImportDocument Article(string pairingText, string url = Url) => new(
        "Pairing the Quasar Relay",
        url,
        SourceTypes.Manual,
        AccessRoles.Public,
        [
            new ImportSection("", "The Quasar Relay links two telescope mounts over a private channel."),
            new ImportSection("Pairing  the relay", pairingText),
            new ImportSection("Troubleshooting", "If the quasar relay beacon blinks amber, move the mounts closer together."),
        ]);

    private static async Task<ImportResponse> ImportAsync(HttpClient client, params ImportDocument[] docs)
    {
        var response = await client.PostAsJsonAsync("/api/documents/import", new ImportRequest(docs), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadAsync<ImportResponse>();
    }

    [Fact]
    public async Task Imported_article_is_cited_by_section_with_its_source_url_and_reimport_is_idempotent()
    {
        var agent = factory.ClientFor(AccessRoles.SupportAgent);
        const string pairing = "To pair the Quasar Relay, hold the Link dial for 9 seconds until the beacon turns teal.";

        var first = await ImportAsync(agent, Article(pairing));
        Assert.Equal(1, first.Created);
        Assert.True(first.Chunks >= 3);
        var docId = first.Results.Single().DocumentId;

        // Imports are published straight away, so customers can ask about them.
        var answer = await (await factory.ClientFor(AccessRoles.Public).AskAsync("How do I pair the Quasar Relay Link dial?")).ReadAsync<ChatAnswer>();
        var citation = answer.Citations.First(c => c.DocumentId == docId);
        Assert.Equal(Url, citation.SourceUrl);
        Assert.Contains(answer.Citations, c => c.DocumentId == docId && c.PageOrTicketId == "Pairing the relay");

        var list = await (await agent.GetAsync("/api/documents", Ct)).ReadAsync<DocumentListResponse>();
        var item = list.Documents.Single(d => d.Id == docId);
        Assert.Equal(Url, item.SourceUrl);
        Assert.Equal(3, item.PageCount);
        Assert.True(item.CanDelete);

        // Same content again: nothing is re-embedded.
        var again = await ImportAsync(agent, Article(pairing));
        Assert.Equal(1, again.Unchanged);
        Assert.Equal(docId, again.Results.Single().DocumentId);

        // Edited upstream: replaced in place, never duplicated.
        var edited = await ImportAsync(agent, Article(pairing.Replace("9 seconds", "12 seconds")));
        Assert.Equal(1, edited.Updated);
        Assert.NotEqual(docId, edited.Results.Single().DocumentId);
        Assert.Equal(1L, await factory.QueryScalarAsync<long>("SELECT COUNT(*) FROM documents WHERE source_url = $u", ("$u", Url)));
    }

    [Fact]
    public async Task Customers_cannot_import()
    {
        var response = await factory.ClientFor(AccessRoles.Public)
            .PostAsJsonAsync("/api/documents/import", new ImportRequest([Article("Hold the dial.")]), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Invalid_items_fail_individually_without_blocking_the_batch()
    {
        var agent = factory.ClientFor(AccessRoles.SupportAgent);
        var result = await ImportAsync(agent,
            Article("Hold the Link dial.", "not-a-url"),
            Article("Hold the Link dial.", "https://help.example.test/article/43-relay") with { AccessRole = AccessRoles.HrAdmin },
            Article("Hold the Link dial for 4 seconds.", "https://help.example.test/article/44-relay"));

        Assert.Equal(2, result.Failed);
        Assert.Equal(1, result.Created);
        Assert.Contains("http", result.Results[0].Error);
        Assert.Contains("cannot import", result.Results[1].Error);
    }

    [Fact]
    public async Task Batches_are_capped()
    {
        var docs = Enumerable.Range(0, DocumentEndpoints.MaxImportBatch + 1)
            .Select(i => Article("Hold the Link dial.", $"https://help.example.test/article/{i}"))
            .ToArray();
        var response = await factory.ClientFor(AccessRoles.SupportAgent)
            .PostAsJsonAsync("/api/documents/import", new ImportRequest(docs), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("4", "page 4")]
    [InlineData("Pairing the relay", "section \"Pairing the relay\"")]
    public void Locators_distinguish_pdf_pages_from_article_sections(string id, string expected) =>
        Assert.Equal(expected, SourceLocator.Describe(id));

    [Fact]
    public async Task Config_reports_product_name()
    {
        var config = await (await factory.CreateClient().GetAsync("/api/config", Ct)).ReadAsync<AppConfigResponse>();
        Assert.False(string.IsNullOrWhiteSpace(config.ProductName));
    }
}
