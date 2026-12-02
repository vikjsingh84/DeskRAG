using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace DeskRAG.Tests.Infrastructure;

/// <summary>Web pages served to URL imports, keyed by absolute URL. Unknown URLs return 404.</summary>
public sealed class FakeWebPages
{
    private readonly ConcurrentDictionary<string, (string Body, string ContentType)> _pages = new();

    public void Set(string url, string html, string contentType = "text/html; charset=utf-8") => _pages[url] = (html, contentType);

    public bool TryGet(Uri url, out (string Body, string ContentType) page) => _pages.TryGetValue(url.AbsoluteUri, out page);
}

public sealed class FakeWebPageHandler(FakeWebPages pages) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!pages.TryGet(request.RequestUri!, out var page))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });

        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(page.Body));
        content.Headers.TryAddWithoutValidation("Content-Type", page.ContentType);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content, RequestMessage = request });
    }
}