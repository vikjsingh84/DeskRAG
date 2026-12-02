using Microsoft.Data.Sqlite;

namespace DeskRAG.Api.Data;

public static class DocumentStatus
{
    public const string Approved = "approved";
    public const string Pending = "pending";
}

public sealed record NewDocument(
    string Title, string? FileName, string SourceType, string AccessRole, string Origin, string ContentHash,
    string Status = DocumentStatus.Approved, string? UploadedBy = null, string? SourceUrl = null);

public sealed record NewPage(string PageOrTicketId, int Order, string Text);

public sealed record NewChunk(int ChunkIndex, string PageOrTicketId, string RawText, int CharStart, int CharEnd, float[]? Embedding);

public sealed record DocumentSummary(
    long Id, string Title, string? FileName, string SourceType, string AccessRole, string Origin,
    int PageCount, int ChunkCount, int PendingEmbeddings, string CreatedAt,
    string Status, string? UploadedBy, string? ReviewedBy, string? ReviewedAt, string? SourceUrl = null);

public sealed record ChunkContext(
    long ChunkId, long DocumentId, string DocTitle, string SourceType, string PageOrTicketId, string AccessRole,
    string RawText, int CharStart, int CharEnd, string PageText, string? SourceUrl = null);

public sealed record DatabaseCounts(int Documents, int Chunks, int PendingEmbeddings, int PendingReview, int Escalations);

public sealed class DocumentRepository(SqliteConnectionFactory factory, KnowledgeBaseVersion version)
{
    public async Task<bool> AnyAsync(CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM documents)";
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct)) == 1;
    }

    public async Task<long?> FindByHashAsync(string contentHash, string accessRole, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM documents WHERE content_hash = $hash AND access_role = $role LIMIT 1";
        command.Parameters.AddWithValue("$hash", contentHash);
        command.Parameters.AddWithValue("$role", accessRole);
        return await command.ExecuteScalarAsync(ct) is long id ? id : null;
    }

    /// <summary>The document imported from <paramref name="sourceUrl"/>, if any (newest first).</summary>
    public async Task<(long Id, string ContentHash, string AccessRole)?> FindBySourceUrlAsync(string sourceUrl, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, content_hash, access_role FROM documents WHERE source_url = $url ORDER BY id DESC LIMIT 1";
        command.Parameters.AddWithValue("$url", sourceUrl);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return (reader.GetInt64(0), reader.GetString(1), reader.GetString(2));
    }

    /// <summary>Inserts a document with its pages and chunks in one transaction.</summary>
    public async Task<long> InsertAsync(
        NewDocument document, IReadOnlyList<NewPage> pages, IReadOnlyList<NewChunk> chunks, string? embeddingModel,
        CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);

        long documentId;
        await using (var insertDoc = connection.CreateCommand())
        {
            insertDoc.Transaction = tx;
            insertDoc.CommandText = """
                INSERT INTO documents (title, file_name, source_type, access_role, origin, page_count, content_hash,
                                       created_at, status, uploaded_by, source_url)
                VALUES ($title, $file, $type, $role, $origin, $pages, $hash, $created, $status, $by, $url)
                RETURNING id
                """;
            insertDoc.Parameters.AddWithValue("$title", document.Title);
            insertDoc.Parameters.AddWithValue("$file", (object?)document.FileName ?? DBNull.Value);
            insertDoc.Parameters.AddWithValue("$type", document.SourceType);
            insertDoc.Parameters.AddWithValue("$role", document.AccessRole);
            insertDoc.Parameters.AddWithValue("$origin", document.Origin);
            insertDoc.Parameters.AddWithValue("$pages", pages.Count);
            insertDoc.Parameters.AddWithValue("$hash", document.ContentHash);
            insertDoc.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O"));
            insertDoc.Parameters.AddWithValue("$status", document.Status);
            insertDoc.Parameters.AddWithValue("$by", (object?)document.UploadedBy ?? DBNull.Value);
            insertDoc.Parameters.AddWithValue("$url", (object?)document.SourceUrl ?? DBNull.Value);
            documentId = (long)(await insertDoc.ExecuteScalarAsync(ct))!;
        }

        await using (var insertPage = connection.CreateCommand())
        {
            insertPage.Transaction = tx;
            insertPage.CommandText = """
                INSERT INTO document_pages (document_id, page_or_ticket_id, page_order, text)
                VALUES ($doc, $page, $order, $text)
                """;
            var pDoc = insertPage.Parameters.Add("$doc", SqliteType.Integer);
            var pPage = insertPage.Parameters.Add("$page", SqliteType.Text);
            var pOrder = insertPage.Parameters.Add("$order", SqliteType.Integer);
            var pText = insertPage.Parameters.Add("$text", SqliteType.Text);
            foreach (var page in pages)
            {
                pDoc.Value = documentId;
                pPage.Value = page.PageOrTicketId;
                pOrder.Value = page.Order;
                pText.Value = page.Text;
                await insertPage.ExecuteNonQueryAsync(ct);
            }
        }

        await using (var insertChunk = connection.CreateCommand())
        {
            insertChunk.Transaction = tx;
            insertChunk.CommandText = """
                INSERT INTO chunks (document_id, chunk_index, source_type, doc_title, page_or_ticket_id, access_role,
                                    raw_text, char_start, char_end, embedding, embedding_dim, embedding_model)
                VALUES ($doc, $idx, $type, $title, $page, $role, $text, $start, $end, $emb, $dim, $model)
                """;
            insertChunk.Parameters.AddWithValue("$doc", documentId);
            insertChunk.Parameters.AddWithValue("$type", document.SourceType);
            insertChunk.Parameters.AddWithValue("$title", document.Title);
            insertChunk.Parameters.AddWithValue("$role", document.AccessRole);
            var pIdx = insertChunk.Parameters.Add("$idx", SqliteType.Integer);
            var pPage = insertChunk.Parameters.Add("$page", SqliteType.Text);
            var pText = insertChunk.Parameters.Add("$text", SqliteType.Text);
            var pStart = insertChunk.Parameters.Add("$start", SqliteType.Integer);
            var pEnd = insertChunk.Parameters.Add("$end", SqliteType.Integer);
            var pEmb = insertChunk.Parameters.Add("$emb", SqliteType.Blob);
            var pDim = insertChunk.Parameters.Add("$dim", SqliteType.Integer);
            var pModel = insertChunk.Parameters.Add("$model", SqliteType.Text);
            foreach (var chunk in chunks)
            {
                pIdx.Value = chunk.ChunkIndex;
                pPage.Value = chunk.PageOrTicketId;
                pText.Value = chunk.RawText;
                pStart.Value = chunk.CharStart;
                pEnd.Value = chunk.CharEnd;
                pEmb.Value = chunk.Embedding is null ? DBNull.Value : VectorBlob.ToBlob(chunk.Embedding);
                pDim.Value = chunk.Embedding is null ? DBNull.Value : chunk.Embedding.Length;
                pModel.Value = chunk.Embedding is null || embeddingModel is null ? DBNull.Value : embeddingModel;
                await insertChunk.ExecuteNonQueryAsync(ct);
            }
        }

        await tx.CommitAsync(ct);
        version.Bump();
        return documentId;
    }

    private const string SummarySelect = """
        SELECT d.id, d.title, d.file_name, d.source_type, d.access_role, d.origin, d.page_count, d.created_at,
               COUNT(c.id),
               COALESCE(SUM(CASE WHEN c.embedding IS NULL THEN 1 ELSE 0 END), 0),
               d.status, d.uploaded_by, d.reviewed_by, d.reviewed_at, d.source_url
        FROM documents d
        LEFT JOIN chunks c ON c.document_id = d.id

        """;

    public async Task<IReadOnlyList<DocumentSummary>> ListAsync(CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = SummarySelect + """
            GROUP BY d.id
            ORDER BY d.status DESC, d.source_type, d.origin DESC, d.title
            """;
        return await ReadSummariesAsync(command, ct);
    }

    public async Task<DocumentSummary?> GetAsync(long id, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = SummarySelect + """
            WHERE d.id = $id
            GROUP BY d.id
            """;
        command.Parameters.AddWithValue("$id", id);
        return (await ReadSummariesAsync(command, ct)).FirstOrDefault();
    }

    private static async Task<List<DocumentSummary>> ReadSummariesAsync(SqliteCommand command, CancellationToken ct)
    {
        var results = new List<DocumentSummary>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(new DocumentSummary(
                reader.GetInt64(0), reader.GetString(1), reader.GetNullableString(2), reader.GetString(3),
                reader.GetString(4), reader.GetString(5), reader.GetInt32(6), reader.GetInt32(8), reader.GetInt32(9),
                reader.GetString(7), reader.GetString(10), reader.GetNullableString(11), reader.GetNullableString(12),
                reader.GetNullableString(13), reader.GetNullableString(14)));
        }
        return results;
    }

    /// <summary>Marks a pending document as approved. Returns false if it was not pending.</summary>
    public async Task<bool> ApproveAsync(long id, string reviewer, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE documents SET status = 'approved', reviewed_by = $by, reviewed_at = $at
            WHERE id = $id AND status = 'pending'
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$by", reviewer);
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        var changed = await command.ExecuteNonQueryAsync(ct) == 1;
        if (changed) version.Bump();
        return changed;
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        foreach (var sql in new[] { "DELETE FROM chunks WHERE document_id = $id", "DELETE FROM document_pages WHERE document_id = $id", "DELETE FROM documents WHERE id = $id" })
        {
            await using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = sql;
            command.Parameters.AddWithValue("$id", id);
            await command.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        version.Bump();
    }

    /// <summary>
    /// Returns a chunk with its full page text, but only if the chunk is inside the caller's role scope.
    /// Documents awaiting review are visible to reviewers only.
    /// </summary>
    public async Task<ChunkContext?> GetChunkContextAsync(
        long chunkId, IReadOnlyList<string> roleScope, bool includePending, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        var roles = command.AddInList("r", roleScope);
        command.CommandText = $"""
            SELECT c.id, c.document_id, c.doc_title, c.source_type, c.page_or_ticket_id, c.access_role,
                   c.raw_text, c.char_start, c.char_end, p.text, d.source_url
            FROM chunks c
            JOIN documents d ON d.id = c.document_id
            JOIN document_pages p ON p.document_id = c.document_id AND p.page_or_ticket_id = c.page_or_ticket_id
            WHERE c.id = $id AND c.access_role IN ({roles}) AND (d.status = 'approved' OR $pending = 1)
            """;
        command.Parameters.AddWithValue("$id", chunkId);
        command.Parameters.AddWithValue("$pending", includePending ? 1 : 0);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new ChunkContext(
            reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
            reader.GetString(5), reader.GetString(6), reader.GetInt32(7), reader.GetInt32(8), reader.GetString(9),
            reader.GetNullableString(10));
    }

    public async Task<DatabaseCounts> CountsAsync(string embeddingModel, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT (SELECT COUNT(*) FROM documents),
                   (SELECT COUNT(*) FROM chunks),
                   (SELECT COUNT(*) FROM chunks WHERE embedding IS NULL OR embedding_model IS NOT $model),
                   (SELECT COUNT(*) FROM documents WHERE status = 'pending'),
                   (SELECT COUNT(*) FROM support_escalations)
            """;
        command.Parameters.AddWithValue("$model", embeddingModel);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new DatabaseCounts(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4));
    }
}
