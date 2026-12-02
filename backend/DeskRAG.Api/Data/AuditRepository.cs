namespace DeskRAG.Api.Data;

public sealed record AuditEntry(long Id, string At, string Actor, string ActorRole, string Action, string? Target, string? Detail);

public static class AuditActions
{
    public const string SignIn = "auth.sign_in";
    public const string Upload = "document.upload";
    public const string Import = "document.import";
    public const string Approve = "document.approve";
    public const string Reject = "document.reject";
    public const string Delete = "document.delete";
    public const string EscalationCreate = "escalation.create";
    public const string EscalationDelete = "escalation.delete";
    public const string RetentionPurge = "retention.purge";
}

/// <summary>Append-only record of knowledge-base changes and personal-data handling. Never stores document text.</summary>
public sealed class AuditRepository(SqliteConnectionFactory factory)
{
    public async Task WriteAsync(string actor, string actorRole, string action, string? target, string? detail, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO audit_log (at, actor, actor_role, action, target, detail)
            VALUES ($at, $actor, $role, $action, $target, $detail)
            """;
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("$actor", actor);
        command.Parameters.AddWithValue("$role", actorRole);
        command.Parameters.AddWithValue("$action", action);
        command.Parameters.AddWithValue("$target", (object?)target ?? DBNull.Value);
        command.Parameters.AddWithValue("$detail", (object?)detail ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<AuditEntry>> ListAsync(int limit, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, at, actor, actor_role, action, target, detail
            FROM audit_log ORDER BY id DESC LIMIT $limit
            """;
        command.Parameters.AddWithValue("$limit", limit);
        var results = new List<AuditEntry>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(new AuditEntry(
                reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.GetNullableString(5), reader.GetNullableString(6)));
        }
        return results;
    }

    public async Task<int> PurgeOlderThanAsync(DateTimeOffset cutoff, CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM audit_log WHERE at < $cutoff";
        command.Parameters.AddWithValue("$cutoff", cutoff.ToString("O"));
        return await command.ExecuteNonQueryAsync(ct);
    }
}
