using System.Net;
using System.Net.Http.Json;
using DeskRAG.Api.Endpoints;
using DeskRAG.Api.Ingestion;
using DeskRAG.Api.Rag;
using DeskRAG.Tests.Infrastructure;

namespace DeskRAG.Tests;

public sealed class UrlImportTests(DeskRagFactory factory) : IClassFixture<DeskRagFactory>
{
    private static string ZephyrHtml(string storage = "keep the module between 5 and 35 degrees Celsius", string title = "Zephyr Antenna Guide") => $$"""
        <!doctype html>
        <html><head><title>Zephyr guide | Example Help</title><meta property="og:title" content="{{title}}"></head>
        <body>
          <header><nav><a href="/">Home</a> <a href="/contact">Contact us</a></nav></header>
          <article>
            <h1>Zephyr Antenna Guide</h1>
            <p>The Zephyr antenna module ZX-7731 extends range for outdoor installs.</p>
            <h2>Calibration</h2>
            <p>To calibrate the Zephyr antenna module, hold the Sync button for 7 seconds until the orbit ring glows purple.</p>
            <h2>Storage</h2>
            <ul><li>Zephyr antenna module storage: {{storage}}.</li><li>Keep it dry.</li></ul>
          </article>
          <footer>Copyright Example Help</footer>
          <script>trackPageView()</script>
        </body></html>
        """;

    private static Task<HttpResponseMessage> ImportAsync(HttpClient client, string url, string accessRole, string sourceType = SourceTypes.Manual) =>
        client.PostAsJsonAsync("/api/documents/import-url", new { url, accessRole, sourceType }, Ct);

    [Fact]
    public async Task Customer_import_is_held_for_review_then_retrievable_once_approved()
    {
        const string url = "https://help.example.test/article/zephyr-review";
        factory.Pages.Set(url, ZephyrHtml(title: "Zephyr Review Guide")
            .Replace("Sync button for 7 seconds until the orbit ring glows purple", "Halo key for 9 seconds until the nimbus lamp blinks teal")
            .Replace("calibrate the Zephyr antenna module", "calibrate the Quasar relay beacon"));
        var client = factory.ClientFor(AccessRoles.Public);

        var import = await (await ImportAsync(client, url, AccessRoles.Public)).ReadAsync<UrlImportResponse>();
        Assert.Equal("pending", import.Status);
        Assert.Equal("created", import.Outcome);
        Assert.Equal("Zephyr Review Guide", import.Title);
        Assert.Equal(url, import.SourceUrl);
        Assert.Equal(3, import.PageCount);
        Assert.True(import.ChunkCount >= 3);
        Assert.Null(import.Note);

        // Unreviewed content is invisible to retrieval and to other customers.
        var before = await (await client.AskAsync("How do I calibrate the Quasar relay beacon?")).ReadAsync<ChatAnswer>();
        Assert.DoesNotContain(before.Citations, c => c.DocTitle == "Zephyr Review Guide");
        var listing = await (await client.GetAsync("/api/documents", Ct)).ReadAsync<DocumentListResponse>();
        Assert.DoesNotContain(listing.Documents, d => d.Id == import.DocumentId);

        var agent = factory.ClientFor(AccessRoles.SupportAgent);
        var queue = await (await agent.GetAsync("/api/documents", Ct)).ReadAsync<DocumentListResponse>();
        Assert.Contains(queue.Documents, d => d.Id == import.DocumentId && d.CanReview);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/documents/{import.DocumentId}/approve", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsync($"/api/documents/{import.DocumentId}/approve", null, Ct)).StatusCode);

        factory.Frontier.Enqueue("Hold the Halo key for 9 seconds until the nimbus lamp blinks teal [1].");
        var answer = await (await client.AskAsync("How do I calibrate the Quasar relay beacon?")).ReadAsync<ChatAnswer>();

        Assert.False(answer.RequiresHandoff);
        var cited = Assert.Single(answer.Citations, c => c.DocTitle == "Zephyr Review Guide" && c.PageOrTicketId == "Calibration");
        Assert.Equal(url, cited.SourceUrl);
        Assert.Contains("nimbus lamp blinks teal", factory.Frontier.LastSystemPrompt);
        Assert.DoesNotContain("trackPageView", factory.Frontier.LastSystemPrompt);
        Assert.DoesNotContain("Contact us", factory.Frontier.LastSystemPrompt);
    }

    [Fact]
    public async Task Staff_reimport_updates_the_page_and_unchanged_pages_are_left_alone()
    {
        const string url = "https://help.example.test/article/zephyr-update";
        factory.Pages.Set(url, ZephyrHtml());
        var agent = factory.ClientFor(AccessRoles.SupportAgent);

        var first = await (await ImportAsync(agent, url, AccessRoles.Public)).ReadAsync<UrlImportResponse>();
        Assert.Equal("created", first.Outcome);
        Assert.Equal("approved", first.Status);

        var same = await (await ImportAsync(agent, url, AccessRoles.Public)).ReadAsync<UrlImportResponse>();
        Assert.Equal("unchanged", same.Outcome);
        Assert.Equal(first.DocumentId, same.DocumentId);

        factory.Pages.Set(url, ZephyrHtml("keep the module between 0 and 40 degrees Celsius"));
        var updated = await (await ImportAsync(agent, url, AccessRoles.Public)).ReadAsync<UrlImportResponse>();
        Assert.Equal("updated", updated.Outcome);
        Assert.NotEqual(first.DocumentId, updated.DocumentId);

        Assert.Equal(1L, await factory.QueryScalarAsync<long>("SELECT COUNT(*) FROM documents WHERE source_url = $u", ("$u", url)));
        Assert.Equal(0L, await factory.QueryScalarAsync<long>("SELECT COUNT(*) FROM documents WHERE id = $id", ("$id", first.DocumentId)));
    }

    [Fact]
    public async Task Customer_cannot_replace_a_page_that_is_already_imported()
    {
        const string url = "https://help.example.test/article/zephyr-duplicate";
        factory.Pages.Set(url, ZephyrHtml());
        Assert.Equal(HttpStatusCode.OK, (await ImportAsync(factory.ClientFor(AccessRoles.SupportAgent), url, AccessRoles.Public)).StatusCode);

        factory.Pages.Set(url, ZephyrHtml("somewhere else entirely"));
        var response = await ImportAsync(factory.ClientFor(AccessRoles.Public), url, AccessRoles.Public);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Customer_cannot_import_into_restricted_tier()
    {
        const string url = "https://help.example.test/article/zephyr-restricted";
        factory.Pages.Set(url, ZephyrHtml());
        var response = await ImportAsync(factory.ClientFor(AccessRoles.Public), url, AccessRoles.HrAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ftp://help.example.test/file")]
    [InlineData("https://user:secret@help.example.test/article")]
    public async Task Invalid_url_is_rejected(string url)
    {
        var response = await ImportAsync(factory.ClientFor(AccessRoles.SupportAgent), url, AccessRoles.Public);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Missing_page_is_reported_as_unavailable()
    {
        var response = await ImportAsync(factory.ClientFor(AccessRoles.SupportAgent), "https://help.example.test/missing", AccessRoles.Public);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("page_unavailable", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Non_html_response_is_rejected()
    {
        const string url = "https://help.example.test/manual.pdf";
        factory.Pages.Set(url, "%PDF-1.7", "application/pdf");
        var response = await ImportAsync(factory.ClientFor(AccessRoles.SupportAgent), url, AccessRoles.Public);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Page_without_text_is_rejected()
    {
        const string url = "https://help.example.test/empty";
        factory.Pages.Set(url, "<html><body><nav>Home</nav><script>x()</script></body></html>");
        var response = await ImportAsync(factory.ClientFor(AccessRoles.SupportAgent), url, AccessRoles.Public);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("no_text", await response.Content.ReadAsStringAsync(Ct));
    }
}

public sealed class HtmlArticleExtractorTests
{
    private static readonly Uri Url = new("https://help.example.test/article/42-reset");

    [Fact]
    public void Extracts_title_and_sections_and_drops_page_chrome()
    {
        var article = HtmlArticleExtractor.Extract("""
            <html><head><title>Reset | Help</title></head><body>
              <nav>Menu</nav>
              <div id="fullArticle">
                <h1>Factory reset</h1>
                <p>Resetting erases all settings.</p>
                <h2>Steps</h2>
                <ol><li>Unplug the router.</li><li>Hold Reset for 15 seconds.</li></ol>
                <h2>Ports</h2>
                <table><tr><th>Port</th><th>Use</th></tr><tr><td>WAN</td><td>Modem</td></tr></table>
              </div>
              <footer>Footer text</footer>
            </body></html>
            """, Url);

        Assert.Equal("Factory reset", article.Title);
        Assert.Equal(Url.AbsoluteUri, article.SourceUrl);
        Assert.Equal(["Overview", "Steps", "Ports"], article.Sections.Select(s => s.Heading));
        Assert.Contains("1. Unplug the router.", article.Sections[1].Text);
        Assert.Contains("2. Hold Reset for 15 seconds.", article.Sections[1].Text);
        Assert.Contains("WAN | Modem", article.Sections[2].Text);
        var all = string.Join("\n", article.Sections.Select(s => s.Text));
        Assert.DoesNotContain("Menu", all);
        Assert.DoesNotContain("Footer text", all);
    }

    [Fact]
    public void Falls_back_to_the_page_title_then_the_url()
    {
        Assert.Equal("Reset | Help", HtmlArticleExtractor.Extract("<html><head><title>Reset | Help</title></head><body><p>Text</p></body></html>", Url).Title);
        Assert.Equal("42 reset", HtmlArticleExtractor.Extract("<html><body><p>Text</p></body></html>", Url).Title);
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("93.184.216.34", true)]
    [InlineData("2606:4700::1111", true)]
    public void Only_public_addresses_are_reachable(string address, bool expected) =>
        Assert.Equal(expected, WebPageImporter.IsPublic(IPAddress.Parse(address)));
}