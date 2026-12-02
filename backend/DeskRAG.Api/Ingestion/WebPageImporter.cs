using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using DeskRAG.Api.Options;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Ingestion;

public sealed class WebPageFetchException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record WebSection(string Heading, string Text);

public sealed record WebArticle(string Title, string SourceUrl, IReadOnlyList<WebSection> Sections);

/// <summary>
/// Downloads a web page and turns it into an article: a title and plain-text sections split at its headings.
/// Only public addresses are contacted (unless Rag:AllowPrivateNetworkUrls is set), checked when each connection is
/// opened, so redirects and DNS tricks cannot reach the server's own network.
/// </summary>
public sealed class WebPageImporter(IHttpClientFactory httpFactory, IOptions<RagOptions> rag)
{
    public const string HttpClientName = "web-import";

    public static void Register(IServiceCollection services)
    {
        services.AddHttpClient(HttpClientName, (sp, c) =>
            {
                c.Timeout = TimeSpan.FromSeconds(Math.Max(5, sp.GetRequiredService<IOptions<RagOptions>>().Value.FetchTimeoutSeconds));
                c.DefaultRequestHeaders.UserAgent.ParseAdd("DeskRAG-Importer/1.0");
                c.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,text/plain;q=0.5");
            })
            .ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var allowPrivate = sp.GetRequiredService<IOptions<RagOptions>>().Value.AllowPrivateNetworkUrls;
                return new SocketsHttpHandler
                {
                    AllowAutoRedirect = true,
                    MaxAutomaticRedirections = 5,
                    AutomaticDecompression = DecompressionMethods.All,
                    UseProxy = false,
                    ConnectCallback = (context, ct) => ConnectAsync(context, allowPrivate, ct),
                };
            });
        services.AddSingleton<WebPageImporter>();
    }

    public async Task<WebArticle> FetchAsync(Uri url, CancellationToken ct)
    {
        var maxBytes = Math.Max(1, rag.Value.MaxPageMegabytes) * 1024L * 1024L;
        HttpResponseMessage response;
        try
        {
            response = await httpFactory.CreateClient(HttpClientName).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new WebPageFetchException($"{url.Host} did not respond in time.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new WebPageFetchException(ex.InnerException is BlockedAddressException blocked
                ? blocked.Message
                : $"Could not connect to {url.Host}.", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new WebPageFetchException($"{url.Host} answered HTTP {(int)response.StatusCode}.");

            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "text/html";
            var isHtml = mediaType is "text/html" or "application/xhtml+xml";
            if (!isHtml && mediaType != "text/plain")
                throw new WebPageFetchException($"The address returned {mediaType}, not a web page.");
            if (response.Content.Headers.ContentLength > maxBytes)
                throw new WebPageFetchException($"The page is larger than {rag.Value.MaxPageMegabytes} MB.");

            var bytes = await ReadLimitedAsync(response.Content, maxBytes, ct);
            var finalUrl = response.RequestMessage?.RequestUri ?? url;
            if (isHtml) return HtmlArticleExtractor.Extract(bytes, response.Content.Headers.ContentType?.CharSet, finalUrl);

            var text = TextNormalizer.Normalize(DecodeText(bytes, response.Content.Headers.ContentType));
            return new WebArticle(TitleFromUrl(finalUrl), finalUrl.AbsoluteUri, text.Length == 0 ? [] : [new WebSection("Overview", text)]);
        }
    }

    private async Task<byte[]> ReadLimitedAsync(HttpContent content, long maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > maxBytes)
                throw new WebPageFetchException($"The page is larger than {rag.Value.MaxPageMegabytes} MB.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static string DecodeText(byte[] bytes, MediaTypeHeaderValue? type)
    {
        try
        {
            return (type?.CharSet is { Length: > 0 } cs ? Encoding.GetEncoding(cs.Trim('"')) : Encoding.UTF8).GetString(bytes);
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8.GetString(bytes);
        }
    }

    internal static string TitleFromUrl(Uri url)
    {
        var last = url.Segments.LastOrDefault(s => s.Trim('/').Length > 0)?.Trim('/');
        var title = Uri.UnescapeDataString(last ?? url.Host).Replace('-', ' ').Replace('_', ' ').Trim();
        return title.Length == 0 ? url.Host : char.ToUpperInvariant(title[0]) + title[1..];
    }

    private sealed class BlockedAddressException(string message) : IOException(message);

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, bool allowPrivate, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct);
        var allowed = addresses.Where(a => allowPrivate || IsPublic(a)).ToList();
        if (allowed.Count == 0)
            throw new BlockedAddressException(addresses.Length == 0
                ? $"{host} could not be resolved."
                : $"{host} is on a private or local network, which URL imports cannot reach.");

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed.ToArray(), context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>True for globally routable unicast addresses only.</summary>
    internal static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return !(b[0] is 0 or 10 or 127 || b[0] >= 224
                || (b[0] == 100 && b[1] is >= 64 and <= 127)   // carrier-grade NAT
                || (b[0] == 169 && b[1] == 254)                // link-local, cloud metadata
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2)
                || (b[0] == 198 && b[1] is 18 or 19));
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast
                || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8)); // documentation range
        }
        return false;
    }
}

/// <summary>Turns article HTML into a title and sections split at its headings, dropping navigation and page chrome.</summary>
public static class HtmlArticleExtractor
{
    private static readonly string[] Chrome =
    [
        "script", "style", "noscript", "template", "svg", "canvas", "iframe", "object", "form", "button", "input", "select",
        "nav", "header", "footer", "aside", "[hidden]", "[aria-hidden=true]", "[role=navigation]", "[role=banner]",
        "[role=contentinfo]", "[role=search]",
    ];

    // Most specific first: common article containers, then generic landmarks.
    private static readonly string[] ContentRoots = ["#fullArticle", "article", "main", "[role=main]", "#content", ".content", "body"];

    private static readonly HashSet<string> BlockTags =
    [
        "P", "DIV", "SECTION", "ARTICLE", "MAIN", "BLOCKQUOTE", "PRE", "TABLE", "THEAD", "TBODY", "TFOOT", "UL", "OL", "DL",
        "DT", "DD", "FIGURE", "FIGCAPTION", "H1", "H2", "H3", "H4", "H5", "H6", "HR", "ADDRESS", "DETAILS", "SUMMARY",
    ];

    public static WebArticle Extract(byte[] html, string? charset, Uri url)
    {
        var parser = new HtmlParser();
        using var stream = new MemoryStream(html);
        var document = charset is null
            ? parser.ParseDocument(stream)
            : parser.ParseDocument(Decode(html, charset));
        return Extract(document, url);
    }

    public static WebArticle Extract(string html, Uri url) => Extract(new HtmlParser().ParseDocument(html), url);

    private static string Decode(byte[] html, string charset)
    {
        try { return Encoding.GetEncoding(charset.Trim('"')).GetString(html); }
        catch (ArgumentException) { return Encoding.UTF8.GetString(html); }
    }

    private static WebArticle Extract(IDocument document, Uri url)
    {
        var canonical = document.QuerySelector("link[rel=canonical]")?.GetAttribute("href");
        var sourceUrl = Uri.TryCreate(url, canonical, out var c) && c.Host == url.Host && c.Scheme is "http" or "https"
            ? c : url;

        var title = Clean(document.QuerySelector("meta[property='og:title']")?.GetAttribute("content"));
        foreach (var selector in Chrome)
            foreach (var element in document.QuerySelectorAll(selector).ToList())
                element.Remove();

        var root = ContentRoots.Select(s => document.QuerySelector(s)).FirstOrDefault(e => e is not null && Clean(e.TextContent).Length > 0)
            ?? document.DocumentElement;

        var h1 = root.QuerySelector("h1") ?? document.QuerySelector("h1");
        if (title.Length == 0) title = Clean(h1?.TextContent);
        if (title.Length == 0) title = Clean(document.Title);
        if (title.Length == 0) title = WebPageImporter.TitleFromUrl(url);
        if (h1 is not null && root.Contains(h1)) h1.Remove();

        // Split at the highest heading level the article actually uses below its title.
        var splitAt = new[] { "H2", "H3" }.FirstOrDefault(tag => root.GetElementsByTagName(tag).Length > 0);
        var sections = new List<(string Heading, StringBuilder Text)> { ("Overview", new StringBuilder()) };
        Walk(root, sections, splitAt, listDepth: 0);

        var result = sections
            .Select(s => new WebSection(s.Heading, TextNormalizer.Normalize(s.Text.ToString())))
            .Where(s => s.Text.Length > 0)
            .ToList();
        return new WebArticle(title.Length > 200 ? title[..200] : title, sourceUrl.AbsoluteUri, result);
    }

    private static void Walk(INode node, List<(string Heading, StringBuilder Text)> sections, string? splitAt, int listDepth)
    {
        foreach (var child in node.ChildNodes)
        {
            var text = sections[^1].Text;
            if (child is IText t)
            {
                text.Append(CollapseSpaces(t.Data));
                continue;
            }
            if (child is not IElement e) continue;

            var tag = e.TagName;
            if (tag == splitAt)
            {
                var heading = Clean(e.TextContent);
                if (heading.Length > 0) sections.Add((heading, new StringBuilder()));
                continue;
            }

            switch (tag)
            {
                case "BR":
                    text.Append('\n');
                    continue;
                case "PRE":
                    text.Append("\n\n").Append(e.TextContent.Trim('\n')).Append("\n\n");
                    continue;
                case "LI":
                    var marker = e.ParentElement?.TagName == "OL" ? $"{IndexInList(e)}. " : "- ";
                    text.Append('\n').Append(new string(' ', Math.Max(0, listDepth - 1) * 2)).Append(marker);
                    Walk(e, sections, splitAt, listDepth);
                    text.Append('\n');
                    continue;
                case "UL" or "OL":
                    text.Append('\n');
                    Walk(e, sections, splitAt, listDepth + 1);
                    text.Append('\n');
                    continue;
                case "TR":
                    var cells = e.Children.Where(x => x.TagName is "TD" or "TH").Select(x => Clean(x.TextContent)).Where(x => x.Length > 0);
                    text.Append('\n').Append(string.Join(" | ", cells)).Append('\n');
                    continue;
                case "H1" or "H2" or "H3" or "H4" or "H5" or "H6":
                    text.Append("\n\n").Append(Clean(e.TextContent)).Append('\n');
                    continue;
                case "IMG":
                    continue;
            }

            var block = BlockTags.Contains(tag);
            if (block) text.Append("\n\n");
            Walk(e, sections, splitAt, listDepth);
            if (block) sections[^1].Text.Append("\n\n");
        }
    }

    private static int IndexInList(IElement li) =>
        li.ParentElement!.Children.Where(x => x.TagName == "LI").TakeWhile(x => x != li).Count() + 1;

    private static string CollapseSpaces(string s)
    {
        var sb = new StringBuilder(s.Length);
        var space = false;
        foreach (var ch in s)
        {
            if (char.IsWhiteSpace(ch)) { if (!space) sb.Append(' '); space = true; }
            else { sb.Append(ch); space = false; }
        }
        return sb.ToString();
    }

    private static string Clean(string? s) => string.IsNullOrWhiteSpace(s) ? "" : CollapseSpaces(s).Trim();
}
