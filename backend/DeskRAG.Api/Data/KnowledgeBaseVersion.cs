namespace DeskRAG.Api.Data;

/// <summary>
/// Monotonic counter bumped by every write that changes what retrieval can see
/// (insert, delete, review decision, new embeddings). The in-memory vector index rebuilds when it moves.
/// </summary>
public sealed class KnowledgeBaseVersion
{
    private long _value;

    public long Current => Interlocked.Read(ref _value);

    public void Bump() => Interlocked.Increment(ref _value);
}
