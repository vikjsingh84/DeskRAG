namespace DeskRAG.Api.Data;

public sealed record ChunkCandidate(
    long Id, long DocumentId, string SourceType, string DocTitle, string PageOrTicketId, string AccessRole,
    string RawText, int CharStart, int CharEnd, float[] Embedding, string? SourceUrl = null);

public sealed record ChunkToEmbed(long Id, string SourceType, string DocTitle, string PageOrTicketId, string RawText);

public sealed class ChunkRepository(SqliteConnectionFactory factory, KnowledgeBaseVersion version)
{
    /// <summary>
    /// Every embedded chunk of an approved document, for the in-memory vector index.
    /// The index applies the caller's role scope before any scoring.
    /// </summary>
    public async Task<IReadOnlyList<ChunkCandidate>> GetIndexableAsync(string embeddingModel, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.id, c.document_id, c.source_type, c.doc_title, c.page_or_ticket_id, c.access_role,
                   c.raw_text, c.char_start, c.char_end, c.embedding, d.source_url
            FROM chunks c
            JOIN documents d ON d.id = c.document_id
            WHERE d.status = 'approved'
              AND c.embedding IS NOT NULL
              AND c.embedding_model = $model
            """;
        command.Parameters.AddWithValue("$model", embeddingModel);

        var results = new List<ChunkCandidate>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(new ChunkCandidate(
                reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.GetString(5), reader.GetString(6), reader.GetInt32(7), reader.GetInt32(8),
                VectorBlob.FromBlob((byte[])reader.GetValue(9)), reader.GetNullableString(10)));
        }
        return results;
    }

    /// <summary>Approved chunks still waiting for a vector with the current model, per access tier.</summary>
    public async Task<IReadOnlyDictionary<string, int>> PendingByAccessRoleAsync(string embeddingModel, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.access_role, COUNT(*)
            FROM chunks c
            JOIN documents d ON d.id = c.document_id
            WHERE d.status = 'approved' AND (c.embedding IS NULL OR c.embedding_model IS NOT $model)
            GROUP BY c.access_role
            """;
        command.Parameters.AddWithValue("$model", embeddingModel);
        var result = new Dictionary<string, int>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result[reader.GetString(0)] = reader.GetInt32(1);
        return result;
    }

    /// <summary>FTS5 lookup of exact identifiers, restricted by role scope and to approved documents.</summary>
    public async Task<HashSet<long>> KeywordMatchesAsync(
        IReadOnlyList<string> identifiers, IReadOnlyList<string> roleScope, CancellationToken ct = default)
    {
        var matches = new HashSet<long>();
        if (identifiers.Count == 0) return matches;

        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        var roles = command.AddInList("r", roleScope);
        command.CommandText = $"""
            SELECT c.id
            FROM chunks_fts
            JOIN chunks c ON c.id = chunks_fts.rowid
            JOIN documents d ON d.id = c.document_id
            WHERE chunks_fts MATCH $q AND c.access_role IN ({roles}) AND d.status = 'approved'
            LIMIT 50
            """;
        // Quote each identifier as an FTS5 phrase; "TK-4092" becomes the phrase "tk 4092".
        command.Parameters.AddWithValue("$q",
            string.Join(" OR ", identifiers.Select(i => "\"" + i.Replace("\"", "") + "\"")));

        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) matches.Add(reader.GetInt64(0));
        return matches;
    }

    public async Task<IReadOnlyList<ChunkToEmbed>> GetChunksNeedingEmbeddingAsync(string embeddingModel, int limit, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, source_type, doc_title, page_or_ticket_id, raw_text FROM chunks
            WHERE embedding IS NULL OR embedding_model IS NOT $model
            ORDER BY id LIMIT $limit
            """;
        command.Parameters.AddWithValue("$model", embeddingModel);
        command.Parameters.AddWithValue("$limit", limit);
        var results = new List<ChunkToEmbed>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) results.Add(new ChunkToEmbed(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        return results;
    }

    public async Task<bool> AnyNeedingEmbeddingAsync(string embeddingModel, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM chunks WHERE embedding IS NULL OR embedding_model IS NOT $model)";
        command.Parameters.AddWithValue("$model", embeddingModel);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct)) == 1;
    }

    public async Task UpdateEmbeddingsAsync(IReadOnlyList<(long Id, float[] Vector)> updates, string embeddingModel, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using var command = connection.CreateCommand();
        command.Transaction = (Microsoft.Data.Sqlite.SqliteTransaction)tx;
        command.CommandText = "UPDATE chunks SET embedding = $emb, embedding_dim = $dim, embedding_model = $model WHERE id = $id";
        var pEmb = command.Parameters.Add("$emb", Microsoft.Data.Sqlite.SqliteType.Blob);
        var pDim = command.Parameters.Add("$dim", Microsoft.Data.Sqlite.SqliteType.Integer);
        var pId = command.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Integer);
        command.Parameters.AddWithValue("$model", embeddingModel);
        foreach (var (id, vector) in updates)
        {
            pEmb.Value = VectorBlob.ToBlob(vector);
            pDim.Value = vector.Length;
            pId.Value = id;
            await command.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        version.Bump();
    }
}
