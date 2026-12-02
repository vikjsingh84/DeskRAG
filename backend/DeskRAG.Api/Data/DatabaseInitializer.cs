using Microsoft.Data.Sqlite;

namespace DeskRAG.Api.Data;

public sealed record Migration(int Version, string Name, string Sql);

/// <summary>
/// Applies ordered, versioned schema migrations. Each migration runs once, inside its own transaction,
/// and is recorded in <c>schema_migrations</c>. Never edit a shipped migration: append a new one.
/// </summary>
public sealed class DatabaseInitializer(SqliteConnectionFactory factory, ILogger<DatabaseInitializer> logger)
{
    private const string InitialSchema = """
        CREATE TABLE IF NOT EXISTS documents (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            title         TEXT    NOT NULL,
            file_name     TEXT,
            source_type   TEXT    NOT NULL CHECK (source_type IN ('manual','faq','resolved_ticket','internal_policy')),
            access_role   TEXT    NOT NULL CHECK (access_role IN ('public','support_agent','hr_admin')),
            origin        TEXT    NOT NULL CHECK (origin IN ('seed','upload')),
            page_count    INTEGER NOT NULL,
            content_hash  TEXT    NOT NULL,
            created_at    TEXT    NOT NULL
        );

        -- Full text of each document section (or ticket) so the Source Inspector can show a chunk in context.
        CREATE TABLE IF NOT EXISTS document_pages (
            document_id        INTEGER NOT NULL REFERENCES documents(id) ON DELETE CASCADE,
            page_or_ticket_id  TEXT    NOT NULL,
            page_order         INTEGER NOT NULL,
            text               TEXT    NOT NULL,
            PRIMARY KEY (document_id, page_or_ticket_id)
        );

        -- Retrieval metadata is denormalised onto each chunk so RBAC is a single WHERE clause.
        CREATE TABLE IF NOT EXISTS chunks (
            id                 INTEGER PRIMARY KEY AUTOINCREMENT,
            document_id        INTEGER NOT NULL REFERENCES documents(id) ON DELETE CASCADE,
            chunk_index        INTEGER NOT NULL,
            source_type        TEXT    NOT NULL,
            doc_title          TEXT    NOT NULL,
            page_or_ticket_id  TEXT    NOT NULL,
            access_role        TEXT    NOT NULL,
            raw_text           TEXT    NOT NULL,
            char_start         INTEGER NOT NULL,
            char_end           INTEGER NOT NULL,
            embedding          BLOB,
            embedding_dim      INTEGER,
            embedding_model    TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_chunks_access_role ON chunks(access_role);
        CREATE INDEX IF NOT EXISTS ix_chunks_document    ON chunks(document_id);

        -- FTS5 index used to boost exact identifiers (ticket IDs, error codes).
        CREATE VIRTUAL TABLE IF NOT EXISTS chunks_fts USING fts5(
            raw_text, doc_title, page_or_ticket_id,
            content = 'chunks', content_rowid = 'id', tokenize = 'unicode61'
        );
        CREATE TRIGGER IF NOT EXISTS chunks_ai AFTER INSERT ON chunks BEGIN
            INSERT INTO chunks_fts(rowid, raw_text, doc_title, page_or_ticket_id)
            VALUES (new.id, new.raw_text, new.doc_title, new.page_or_ticket_id);
        END;
        CREATE TRIGGER IF NOT EXISTS chunks_ad AFTER DELETE ON chunks BEGIN
            INSERT INTO chunks_fts(chunks_fts, rowid, raw_text, doc_title, page_or_ticket_id)
            VALUES ('delete', old.id, old.raw_text, old.doc_title, old.page_or_ticket_id);
        END;
        CREATE TRIGGER IF NOT EXISTS chunks_au AFTER UPDATE OF raw_text, doc_title, page_or_ticket_id ON chunks BEGIN
            INSERT INTO chunks_fts(chunks_fts, rowid, raw_text, doc_title, page_or_ticket_id)
            VALUES ('delete', old.id, old.raw_text, old.doc_title, old.page_or_ticket_id);
            INSERT INTO chunks_fts(rowid, raw_text, doc_title, page_or_ticket_id)
            VALUES (new.id, new.raw_text, new.doc_title, new.page_or_ticket_id);
        END;

        CREATE TABLE IF NOT EXISTS support_escalations (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            ticket_id       TEXT    UNIQUE,
            question        TEXT    NOT NULL,
            role            TEXT    NOT NULL,
            mode            TEXT,
            reason          TEXT,
            contact_email   TEXT,
            notes           TEXT,
            status          TEXT    NOT NULL DEFAULT 'open',
            created_at      TEXT    NOT NULL
        );
        """;

    private const string GovernanceAndConversations = """
        ALTER TABLE documents ADD COLUMN status TEXT NOT NULL DEFAULT 'approved' CHECK (status IN ('approved','pending'));
        ALTER TABLE documents ADD COLUMN uploaded_by TEXT;
        ALTER TABLE documents ADD COLUMN reviewed_by TEXT;
        ALTER TABLE documents ADD COLUMN reviewed_at TEXT;
        CREATE INDEX ix_documents_status ON documents(status);

        CREATE INDEX ix_escalations_created ON support_escalations(created_at);

        -- Who did what to the knowledge base and to personal data. Never contains document text.
        CREATE TABLE audit_log (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            at          TEXT NOT NULL,
            actor       TEXT NOT NULL,
            actor_role  TEXT NOT NULL,
            action      TEXT NOT NULL,
            target      TEXT,
            detail      TEXT
        );
        CREATE INDEX ix_audit_at ON audit_log(at);

        -- Server-side chat history. The id is an unguessable capability; owner and role must also match.
        CREATE TABLE conversations (
            id          TEXT PRIMARY KEY,
            owner       TEXT NOT NULL,
            role        TEXT NOT NULL,
            created_at  TEXT NOT NULL,
            updated_at  TEXT NOT NULL
        );
        CREATE INDEX ix_conversations_updated ON conversations(updated_at);

        CREATE TABLE conversation_messages (
            id               INTEGER PRIMARY KEY AUTOINCREMENT,
            conversation_id  TEXT    NOT NULL REFERENCES conversations(id) ON DELETE CASCADE,
            role             TEXT    NOT NULL CHECK (role IN ('user','assistant')),
            content          TEXT    NOT NULL,
            grounded         INTEGER NOT NULL DEFAULT 1,
            created_at       TEXT    NOT NULL
        );
        CREATE INDEX ix_conversation_messages ON conversation_messages(conversation_id, id);
        """;

    public static readonly IReadOnlyList<Migration> Migrations =
    [
        new(1, "initial schema", InitialSchema),
        new(2, "upload review, audit log, conversations", GovernanceAndConversations),
        new(3, "source URLs for imported web articles", """
            ALTER TABLE documents ADD COLUMN source_url TEXT;
            CREATE INDEX ix_documents_source_url ON documents(source_url);
            """),
    ];

    public static int LatestVersion => Migrations[^1].Version;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var connection = await factory.OpenAsync(ct);
        await ExecuteAsync(connection, null, """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version     INTEGER PRIMARY KEY,
                name        TEXT NOT NULL,
                applied_at  TEXT NOT NULL
            );
            """, ct);

        foreach (var migration in Migrations)
        {
            // BEGIN IMMEDIATE takes the write lock first, so a second process waits instead of double-applying.
            await using var tx = connection.BeginTransaction(deferred: false);
            await using (var check = connection.CreateCommand())
            {
                check.Transaction = tx;
                check.CommandText = "SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = $v)";
                check.Parameters.AddWithValue("$v", migration.Version);
                if (Convert.ToInt64(await check.ExecuteScalarAsync(ct)) == 1) continue;
            }

            await ExecuteAsync(connection, tx, migration.Sql, ct);
            await using (var record = connection.CreateCommand())
            {
                record.Transaction = tx;
                record.CommandText = "INSERT INTO schema_migrations (version, name, applied_at) VALUES ($v, $n, $at)";
                record.Parameters.AddWithValue("$v", migration.Version);
                record.Parameters.AddWithValue("$n", migration.Name);
                record.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
                await record.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
            logger.LogInformation("Applied database migration {Version}: {Name}", migration.Version, migration.Name);
        }
    }

    private static async Task ExecuteAsync(SqliteConnection connection, SqliteTransaction? tx, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }
}
