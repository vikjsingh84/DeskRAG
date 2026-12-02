using System.Diagnostics;
using System.Numerics.Tensors;
using System.Text.RegularExpressions;
using DeskRAG.Api.Ai;
using DeskRAG.Api.Data;
using DeskRAG.Api.Ingestion;
using DeskRAG.Api.Options;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Rag;

public sealed record RetrievedChunk(ChunkCandidate Chunk, double Similarity, bool KeywordMatch);

public sealed record RetrievalResult(
    IReadOnlyList<RetrievedChunk> Passing,
    IReadOnlyList<RetrievedChunk> NearMisses,
    int CandidateCount,
    double? TopSimilarity,
    double Threshold,
    IReadOnlyList<string> RoleScope,
    long ElapsedMs,
    int PendingEmbeddings = 0);

public sealed partial class RetrievalService(
    ChunkRepository chunks,
    EmbeddingService embeddings,
    EmbeddingBackfillService backfill,
    VectorIndex index,
    IOptions<RagOptions> options)
{
    /// <summary>
    /// 1. The in-memory index yields only chunks whose access tier is in <paramref name="roleScope"/> (approved documents only).
    /// 2. Cosine similarity (TensorPrimitives) scores each candidate against the query vector.
    /// 3. FTS5 finds exact identifiers such as "TK-4092" or "E-217"; those chunks rank first.
    /// 4. Only chunks at or above the similarity threshold (or exact identifier hits) pass.
    /// </summary>
    public async Task<RetrievalResult> RetrieveAsync(
        string query, IReadOnlyList<string> roleScope, CancellationToken ct, int? topK = null, double? minSimilarity = null)
    {
        var sw = Stopwatch.StartNew();
        var o = options.Value;
        var k = topK ?? o.TopK;
        var threshold = minSimilarity ?? o.MinSimilarityScore;

        var queryVector = await embeddings.EmbedQueryAsync(query, ct);
        var snapshot = await index.GetAsync(ct);
        var pending = snapshot.PendingInScope(roleScope);
        // Never block a question on re-embedding; the worker catches up and the answer reports what is still pending.
        if (pending > 0) backfill.Signal();

        var candidates = snapshot.InScope(roleScope).Where(c => c.Embedding.Length == queryVector.Length).ToList();
        var keywordHits = await chunks.KeywordMatchesAsync(ExtractIdentifiers(query), roleScope, ct);

        var scored = candidates
            .Select(c =>
            {
                var similarity = (double)TensorPrimitives.CosineSimilarity(queryVector, c.Embedding);
                if (double.IsNaN(similarity)) similarity = 0;
                var keyword = keywordHits.Contains(c.Id);
                return new RetrievedChunk(c, similarity, keyword);
            })
            .OrderByDescending(r => r.KeywordMatch).ThenByDescending(r => r.Similarity)
            .ToList();

        var passing = scored.Where(r => r.Similarity >= threshold || r.KeywordMatch).Take(k).ToList();
        var nearMisses = scored.Where(r => !(r.Similarity >= threshold || r.KeywordMatch)).Take(3).ToList();

        sw.Stop();
        return new RetrievalResult(
            passing, nearMisses, candidates.Count,
            scored.Count > 0 ? scored.Max(r => r.Similarity) : null,
            threshold, roleScope, sw.ElapsedMilliseconds, pending);
    }

    /// <summary>Ticket IDs and error codes such as TK-4092, E-217, ERR502.</summary>
    public static IReadOnlyList<string> ExtractIdentifiers(string query) =>
        IdentifierPattern().Matches(query).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    [GeneratedRegex(@"\b[A-Za-z]{1,5}-?\d{2,6}\b")]
    private static partial Regex IdentifierPattern();
}
