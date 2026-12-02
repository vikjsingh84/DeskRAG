using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using DeskRAG.Api.Ai;
using DeskRAG.Api.Data;
using DeskRAG.Api.Options;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Ingestion;

public sealed record SourcePage(string PageOrTicketId, string Text);

public sealed record IngestionRequest(
    string Title, string? FileName, string SourceType, string AccessRole, string Origin, IReadOnlyList<SourcePage> Pages,
    string Status = DocumentStatus.Approved, string? UploadedBy = null, string? SourceUrl = null);

public sealed record IngestionResult(
    long DocumentId, string Title, int PageCount, int ChunkCount, bool Embedded, string? EmbeddingWarning, long DurationMs);

/// <summary>Chunks, embeds and stores a document. New content is retrievable as soon as this returns.</summary>
public sealed class IngestionService(
    DocumentRepository documents,
    EmbeddingService embeddings,
    EmbeddingBackfillService backfill,
    IOptions<RagOptions> rag,
    ILogger<IngestionService> logger)
{
    public static string HashOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public static string HashOf(IEnumerable<SourcePage> pages) =>
        HashOf(Encoding.UTF8.GetBytes(string.Join("\n\f\n", pages.Select(p => p.PageOrTicketId + "\n" + p.Text))));

    /// <param name="tryEmbed">When false, chunks are stored without vectors and embedded later by the backfill.</param>
    public async Task<IngestionResult> IngestAsync(IngestionRequest request, string contentHash, bool tryEmbed, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var options = rag.Value;

        var pages = request.Pages.Select((p, i) => new NewPage(p.PageOrTicketId, i, p.Text)).ToList();
        var pieces = new List<(string Page, TextChunk Chunk)>();
        foreach (var page in request.Pages)
            foreach (var chunk in TextChunker.Chunk(page.Text, options.ChunkSize, options.ChunkOverlap))
                pieces.Add((page.PageOrTicketId, chunk));

        float[][]? vectors = null;
        string? warning = null;
        if (tryEmbed && pieces.Count > 0)
        {
            try
            {
                vectors = [.. await embeddings.EmbedDocumentsAsync(pieces.Select(p => (EmbeddingService.ContextHeader(request.SourceType, request.Title, p.Page), p.Chunk.Text)).ToList(), ct)];
            }
            catch (AiServiceException ex)
            {
                warning = $"{ex.Title}: {ex.Message} Chunks were saved and will be embedded automatically once the endpoint is reachable.";
                logger.LogWarning("Embedding deferred for '{Title}': {Error}", request.Title, ex.Message);
                backfill.Signal();
            }
        }

        var chunks = pieces.Select((p, i) => new NewChunk(i, p.Page, p.Chunk.Text, p.Chunk.Start, p.Chunk.End, vectors?[i])).ToList();
        var documentId = await documents.InsertAsync(
            new NewDocument(request.Title, request.FileName, request.SourceType, request.AccessRole, request.Origin, contentHash,
                request.Status, request.UploadedBy, request.SourceUrl),
            pages, chunks, vectors is null ? null : embeddings.ModelId, ct);

        sw.Stop();
        logger.LogInformation("Ingested '{Title}' ({Role}): {Pages} pages, {Chunks} chunks in {Ms} ms",
            request.Title, request.AccessRole, pages.Count, chunks.Count, sw.ElapsedMilliseconds);

        return new IngestionResult(documentId, request.Title, pages.Count, chunks.Count, vectors is not null, warning, sw.ElapsedMilliseconds);
    }
}
