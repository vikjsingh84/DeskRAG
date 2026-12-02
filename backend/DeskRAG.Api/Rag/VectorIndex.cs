using DeskRAG.Api.Ai;
using DeskRAG.Api.Data;

namespace DeskRAG.Api.Rag;

/// <summary>
/// In-memory snapshot of every approved, embedded chunk, partitioned by access tier.
/// Rebuilt only when <see cref="KnowledgeBaseVersion"/> moves (upload, delete, review, new embeddings),
/// so a chat request no longer reads and deserialises every vector from SQLite.
/// </summary>
public sealed class VectorIndex(ChunkRepository chunks, EmbeddingService embeddings, KnowledgeBaseVersion version, ILogger<VectorIndex> logger)
{
    public sealed record Snapshot(
        long Version, string Model,
        IReadOnlyDictionary<string, ChunkCandidate[]> ByAccessRole,
        IReadOnlyDictionary<string, int> PendingByAccessRole)
    {
        public IEnumerable<ChunkCandidate> InScope(IReadOnlyList<string> scope) =>
            scope.SelectMany(r => ByAccessRole.TryGetValue(r, out var list) ? list : []);

        public int PendingInScope(IReadOnlyList<string> scope) =>
            scope.Sum(r => PendingByAccessRole.GetValueOrDefault(r));
    }

    private readonly SemaphoreSlim _rebuild = new(1, 1);
    private volatile Snapshot? _current;

    public async Task<Snapshot> GetAsync(CancellationToken ct)
    {
        var model = embeddings.ModelId;
        var snapshot = _current;
        if (IsFresh(snapshot, model)) return snapshot!;

        await _rebuild.WaitAsync(ct);
        try
        {
            snapshot = _current;
            if (IsFresh(snapshot, model)) return snapshot!;

            // Read the version first: a write that lands during the load bumps it again and triggers another rebuild.
            var v = version.Current;
            var all = await chunks.GetIndexableAsync(model, ct);
            var pending = await chunks.PendingByAccessRoleAsync(model, ct);
            snapshot = new Snapshot(v, model,
                all.GroupBy(c => c.AccessRole).ToDictionary(g => g.Key, g => g.ToArray()),
                pending);
            _current = snapshot;
            logger.LogDebug("Vector index rebuilt: {Count} chunks (version {Version})", all.Count, v);
            return snapshot;
        }
        finally
        {
            _rebuild.Release();
        }
    }

    private bool IsFresh(Snapshot? s, string model) => s is not null && s.Version == version.Current && s.Model == model;
}
