using Microsoft.Data.Sqlite;

namespace DeskRAG.Api.Data;

public sealed record NewEscalation(string Question, string Role, string? Mode, string? Reason, string? ContactEmail, string? Notes);

public sealed record Escalation(
    long Id, string TicketId, string Question, string Role, string? Mode, string? Reason,
    string? ContactEmail, string? Notes, string Status, string CreatedAt);

public sealed class EscalationRepository(SqliteConnectionFactory factory)
{
    public async Task<Escalation> CreateAsync(NewEscalation e, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        var createdAt = DateTimeOffset.UtcNow.ToString("O");

        long id;
        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = tx;
            insert.CommandText = """
                INSERT INTO support_escalations (question, role, mode, reason, contact_email, notes, status, created_at)
                VALUES ($q, $role, $mode, $reason, $email, $notes, 'open', $created)
                RETURNING id
                """;
            insert.Parameters.AddWithValue("$q", e.Question);
            insert.Parameters.AddWithValue("$role", e.Role);
            insert.Parameters.AddWithValue("$mode", (object?)e.Mode ?? DBNull.Value);
            insert.Parameters.AddWithValue("$reason", (object?)e.Reason ?? DBNull.Value);
            insert.Parameters.AddWithValue("$email", (object?)e.ContactEmail ?? DBNull.Value);
            insert.Parameters.AddWithValue("$notes", (object?)e.Notes ?? DBNull.Value);
            insert.Parameters.AddWithValue("$created", createdAt);
            id = (long)(await insert.ExecuteScalarAsync(ct))!;
        }

        var ticketId = $"ESC-{1000 + id}";
        await using (var update = connection.CreateCommand())
        {
            update.Transaction = tx;
            update.CommandText = "UPDATE support_escalations SET ticket_id = $t WHERE id = $id";
            update.Parameters.AddWithValue("$t", ticketId);
            update.Parameters.AddWithValue("$id", id);
            await update.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new Escalation(id, ticketId, e.Question, e.Role, e.Mode, e.Reason, e.ContactEmail, e.Notes, "open", createdAt);
    }

    public async Task<IReadOnlyList<Escalation>> ListAsync(int limit, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, ticket_id, question, role, mode, reason, contact_email, notes, status, created_at
            FROM support_escalations ORDER BY id DESC LIMIT $limit
            """;
        command.Parameters.AddWithValue("$limit", limit);
        var results = new List<Escalation>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(new Escalation(
                reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetNullableString(4), reader.GetNullableString(5), reader.GetNullableString(6),
                reader.GetNullableString(7), reader.GetString(8), reader.GetString(9)));
        }
        return results;
    }

    public async Task<bool> DeleteAsync(string ticketId, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM support_escalations WHERE ticket_id = $t";
        command.Parameters.AddWithValue("$t", ticketId);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>Retention: removes escalations (and the contact details they hold) created before the cutoff.</summary>
    public async Task<int> PurgeOlderThanAsync(DateTimeOffset cutoff, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM support_escalations WHERE created_at < $cutoff";
        command.Parameters.AddWithValue("$cutoff", cutoff.ToString("O"));
        return await command.ExecuteNonQueryAsync(ct);
    }
}
