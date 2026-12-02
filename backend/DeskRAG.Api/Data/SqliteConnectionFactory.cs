using System.Runtime.InteropServices;
using DeskRAG.Api.Options;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Data;

public sealed class SqliteConnectionFactory
{
    public SqliteConnectionFactory(IOptions<StorageOptions> options, IHostEnvironment env)
    {
        var path = options.Value.DatabasePath;
        DatabasePath = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(env.ContentRootPath, path));
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);

        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            ForeignKeys = true,
            DefaultTimeout = 30,
        }.ToString();
    }

    public string DatabasePath { get; }
    public string ConnectionString { get; }

    public async Task<SqliteConnection> OpenAsync(CancellationToken ct = default)
    {
        var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync(ct);
        return connection;
    }
}

internal static class SqlHelpers
{
    /// <summary>Adds one parameter per value and returns the placeholder list for an <c>IN (...)</c> clause.</summary>
    public static string AddInList(this SqliteCommand command, string prefix, IReadOnlyList<string> values)
    {
        if (values.Count == 0) throw new ArgumentException("IN list must not be empty.", nameof(values));
        var names = new string[values.Count];
        for (var i = 0; i < values.Count; i++)
        {
            names[i] = $"${prefix}{i}";
            command.Parameters.AddWithValue(names[i], values[i]);
        }
        return string.Join(", ", names);
    }

    public static string? GetNullableString(this SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}

/// <summary>Stores <c>float[]</c> embeddings as little-endian BLOBs.</summary>
public static class VectorBlob
{
    public static byte[] ToBlob(ReadOnlySpan<float> vector) => MemoryMarshal.AsBytes(vector).ToArray();

    public static float[] FromBlob(byte[] blob) => MemoryMarshal.Cast<byte, float>(blob).ToArray();
}
