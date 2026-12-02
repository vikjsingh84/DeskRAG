using System.Net.Http.Json;
using System.Text.Json;
using DeskRAG.Api.Ai;
using DeskRAG.Api.Endpoints;
using DeskRAG.Api.Ingestion;
using DeskRAG.Api.Rag;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DeskRAG.Tests.Infrastructure;

/// <summary>
/// Boots the real API against a throwaway SQLite file with fake AI clients, so tests are offline and deterministic.
/// The real SeedService runs (sections → chunk → embed), giving every test class the full sample corpus. Web pages for URL
/// imports are served by <see cref="FakeWebPages"/> instead of the network.
/// </summary>
public class DeskRagFactory : WebApplicationFactory<Program>
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "deskrag-tests", Guid.NewGuid().ToString("N"));

    public DeskRagFactory()
    {
        Directory.CreateDirectory(_root);
        DbPath = Path.Combine(_root, "deskrag-test.db");
    }

    public string DbPath { get; }
    public FakeChatClient Frontier { get; } = new("fake-frontier-model");
    public FakeChatClient Private { get; } = new("fake-private-model");
    public FakeEmbeddingGenerator Embeddings { get; protected init; } = new();
    public FakeWebPages Pages { get; } = new();

    /// <summary>Low threshold suited to the hashed bag-of-words fake (real embedding models use ~0.35).</summary>
    public const double TestThreshold = 0.12;

    protected virtual bool UseFakePrivateClient => true;

    /// <summary>Which chat endpoint answers questions (AiProviders:ChatMode).</summary>
    protected virtual string ChatMode => ModelModes.Frontier;
    protected virtual IEnumerable<KeyValuePair<string, string?>> ExtraSettings => [];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:DatabasePath"] = DbPath,
                ["Storage:SeedOnStartup"] = "true",
                ["Auth:DemoLogin"] = "true",
                ["Auth:SigningKey"] = "test-signing-key-that-is-long-enough-for-hmac-sha256",
                ["RateLimits:ChatPerMinute"] = "10000",
                ["RateLimits:UploadsPerTenMinutes"] = "10000",
                ["RateLimits:EscalationsPerHour"] = "10000",
                ["RateLimits:SignInsPerMinute"] = "10000",
                ["Rag:MinSimilarityScore"] = TestThreshold.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["AiProviders:ChatMode"] = ChatMode,
                ["AiProviders:Frontier:BaseUrl"] = "https://frontier.test/v1",
                ["AiProviders:Frontier:Model"] = "fake-frontier-model",
                ["AiProviders:Frontier:ApiKey"] = "test-key",
                ["AiProviders:Private:Model"] = "fake-private-model",
                ["AiProviders:Embeddings:Model"] = "fake-hash-embeddings",
                ["AiProviders:Embeddings:QueryPrefix"] = "",
                ["AiProviders:Embeddings:DocumentPrefix"] = "",
            });
            config.AddInMemoryCollection(ExtraSettings);
        });

        builder.ConfigureTestServices(services =>
        {
            // Later keyed registrations win, so these replace the real OpenAI-compatible clients.
            services.AddKeyedSingleton<IChatClient>(ModelModes.Frontier, Frontier);
            if (UseFakePrivateClient) services.AddKeyedSingleton<IChatClient>(ModelModes.Private, Private);
            services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(Embeddings);
            // The last primary handler configured wins, replacing the real socket handler.
            services.AddHttpClient(WebPageImporter.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new FakeWebPageHandler(Pages));
        });
    }

    private readonly Dictionary<string, string> _tokens = [];

    /// <summary>Anonymous client for customers; staff roles sign in through the demo endpoint and send a bearer token.</summary>
    public HttpClient ClientFor(string role)
    {
        var client = CreateClient();
        if (role == AccessRoles.Public) return client;

        string? token;
        lock (_tokens) _tokens.TryGetValue(role, out token);
        if (token is null)
        {
            var response = client.PostAsJsonAsync("/api/auth/demo", new { role }, Ct).GetAwaiter().GetResult();
            token = response.ReadAsync<SessionResponse>().GetAwaiter().GetResult().AccessToken;
            lock (_tokens) _tokens[role] = token;
        }
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public async Task<T> QueryScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqliteConnection($"Data Source={DbPath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return (T)Convert.ChangeType((await command.ExecuteScalarAsync())!, typeof(T));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public static class HttpJson
{
    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        if (!response.IsSuccessStatusCode)
            throw new Xunit.Sdk.XunitException($"Expected success but got {(int)response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web)!;
    }

    public static Task<HttpResponseMessage> AskAsync(this HttpClient client, string question, string? conversationId = null) =>
        client.PostAsJsonAsync("/api/chat", new { question, conversationId }, Ct);
}
