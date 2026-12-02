using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DeskRAG.Api.Data;

public sealed record StoredMessage(string Role, string Content, bool Grounded);

/// <summary>
/// Server-side chat history. The client only holds an opaque conversation id, so it cannot inject
/// fabricated assistant turns into the prompt. A conversation is bound to the caller and role that started it.
/// </summary>
public sealed class ConversationRepository(SqliteConnectionFactory factory)
{
    public static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>
    /// Returns the conversation's recent messages, or null when the id is unknown or belongs to another
    /// caller or role (a role change starts a fresh conversation, so restricted answers never leak into a lower tier).
    /// </summary>
    public async Task<IReadOnlyList<StoredMessage>?> GetHistoryAsync(
        string conversationId, string owner, string role, int maxMessages, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using (var check = connection.CreateCommand())
        {
            check.CommandText = "SELECT owner, role FROM conversations WHERE id = $id";
            check.Parameters.AddWithValue("$id", conversationId);
            await using var reader = await check.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct) || reader.GetString(0) != owner || reader.GetString(1) != role) return null;
        }

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT role, content, grounded FROM (
                SELECT id, role, content, grounded FROM conversation_messages
                WHERE conversation_id = $id ORDER BY id DESC LIMIT $limit
            ) ORDER BY id
            """;
        command.Parameters.AddWithValue("$id", conversationId);
        command.Parameters.AddWithValue("$limit", maxMessages);
        var messages = new List<StoredMessage>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct)) messages.Add(new StoredMessage(reader.GetString(0), reader.GetString(1), reader.GetInt64(2) == 1));
        }
        return messages;
    }

    /// <summary>Appends one question/answer exchange, creating the conversation on first use.</summary>
    public async Task AppendExchangeAsync(
        string conversationId, string owner, string role, string question, string answer, bool grounded, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        await using var connection = await factory.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);

        await using (var upsert = connection.CreateCommand())
        {
            upsert.Transaction = tx;
            upsert.CommandText = """
                INSERT INTO conversations (id, owner, role, created_at, updated_at) VALUES ($id, $owner, $role, $now, $now)
                ON CONFLICT(id) DO UPDATE SET updated_at = $now
                """;
            upsert.Parameters.AddWithValue("$id", conversationId);
            upsert.Parameters.AddWithValue("$owner", owner);
            upsert.Parameters.AddWithValue("$role", role);
            upsert.Parameters.AddWithValue("$now", now);
            await upsert.ExecuteNonQueryAsync(ct);
        }

        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = tx;
            insert.CommandText = """
                INSERT INTO conversation_messages (conversation_id, role, content, grounded, created_at)
                VALUES ($id, 'user', $q, 1, $now), ($id, 'assistant', $a, $g, $now)
                """;
            insert.Parameters.AddWithValue("$id", conversationId);
            insert.Parameters.AddWithValue("$q", question);
            insert.Parameters.AddWithValue("$a", answer);
            insert.Parameters.AddWithValue("$g", grounded ? 1 : 0);
            insert.Parameters.AddWithValue("$now", now);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<int> PurgeInactiveSinceAsync(DateTimeOffset cutoff, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        // conversation_messages rows go with them (ON DELETE CASCADE; foreign keys are enabled per connection).
        command.CommandText = "DELETE FROM conversations WHERE updated_at < $cutoff";
        command.Parameters.AddWithValue("$cutoff", cutoff.ToString("O"));
        return await command.ExecuteNonQueryAsync(ct);
    }
}
