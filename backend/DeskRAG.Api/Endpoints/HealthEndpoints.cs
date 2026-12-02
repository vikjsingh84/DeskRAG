using System.Diagnostics;
using System.Net.Http.Headers;
using DeskRAG.Api.Ai;
using DeskRAG.Api.Auth;
using DeskRAG.Api.Data;
using DeskRAG.Api.Options;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Endpoints;

/// <summary>Staff view: adds model, host and the probe outcome for troubleshooting.</summary>
public sealed record ProviderDetail(
    bool Configured, bool? Reachable, bool IsLocal, string Model, string Host, bool ApiKeyConfigured,
    string? ProbeError, long? ProbeMs, DateTimeOffset? CheckedAt);

public sealed record ProbeResult(bool Reachable, string? Error, long Ms, DateTimeOffset CheckedAt);

/// <summary>
/// Probes each endpoint's <c>/models</c> route at most once per interval and shares the result,
/// so the health endpoint cannot be used to make the server hammer the model hosts.
/// </summary>
public sealed class ProviderProbeService(IHttpClientFactory httpFactory, TimeProvider clock)
{
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(10);
    private readonly Dictionary<string, ProbeResult> _cache = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ProbeResult? Cached(AiEndpointOptions o)
    {
        lock (_cache) return _cache.GetValueOrDefault(Key(o));
    }

    public async Task<ProbeResult?> ProbeAsync(AiEndpointOptions o, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(o.BaseUrl)) return null;
        var cached = Cached(o);
        if (cached is not null && clock.GetUtcNow() - cached.CheckedAt < MinInterval) return cached;

        await _gate.WaitAsync(ct);
        try
        {
            cached = Cached(o);
            if (cached is not null && clock.GetUtcNow() - cached.CheckedAt < MinInterval) return cached;

            var sw = Stopwatch.StartNew();
            ProbeResult result;
            try
            {
                var client = httpFactory.CreateClient("probe");
                using var request = new HttpRequestMessage(HttpMethod.Get, o.BaseUrl.TrimEnd('/') + "/models");
                if (!string.IsNullOrWhiteSpace(o.ApiKey)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.ApiKey);
                using var response = await client.SendAsync(request, ct);
                result = new ProbeResult(true, response.IsSuccessStatusCode ? null : $"HTTP {(int)response.StatusCode} from /models",
                    sw.ElapsedMilliseconds, clock.GetUtcNow());
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                result = new ProbeResult(false, ex is TaskCanceledException ? "Timed out after 3s" : ex.GetBaseException().Message,
                    sw.ElapsedMilliseconds, clock.GetUtcNow());
            }
            lock (_cache) _cache[Key(o)] = result;
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Key(AiEndpointOptions o) => o.BaseUrl.TrimEnd('/');
}

public static class HealthEndpoints
{
    public static RouteGroupBuilder MapHealthEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/health", GetAsync)
            .WithSummary("Service status. Staff see endpoint details; ?probe=true re-checks them (results are shared and rate limited).");
        api.MapGet("/health/live", () => Results.Ok(new { status = "ok" })).WithSummary("Liveness probe.");
        api.MapGet("/health/ready", ReadyAsync).WithSummary("Readiness probe: the database is reachable.");
        return api;
    }

    private static async Task<IResult> ReadyAsync(SqliteConnectionFactory db, CancellationToken ct)
    {
        try
        {
            await using var connection = await db.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT MAX(version) FROM schema_migrations";
            var version = Convert.ToInt32(await command.ExecuteScalarAsync(ct));
            return version >= DatabaseInitializer.LatestVersion
                ? Results.Ok(new { status = "ready" })
                : Results.Json(new { status = "migrating" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> GetAsync(
        bool? probe, HttpContext http, DocumentRepository docs, EmbeddingService embeddings, ProviderProbeService probes,
        IOptions<AiProvidersOptions> providers, IOptions<RagOptions> rag, CancellationToken ct)
    {
        var caller = http.GetCaller();
        var p = providers.Value;
        var endpoints = new[] { (Mode: ModelModes.Frontier, Options: p.Frontier), (Mode: ModelModes.Private, Options: p.Private), (Mode: "embeddings", Options: p.Embeddings) };

        var results = probe == true && caller.IsStaff
            ? await Task.WhenAll(endpoints.Select(e => probes.ProbeAsync(e.Options, ct)))
            : endpoints.Select(e => probes.Cached(e.Options)).ToArray();

        // Customers only learn that the service is up; nothing about which services answer or where they run.
        if (!caller.IsStaff) return Results.Ok(new { status = "ok" });

        var counts = await docs.CountsAsync(embeddings.ModelId, ct);
        return Results.Ok(new
        {
            status = "ok",
            providers = new
            {
                frontier = Detail(endpoints[0].Mode, endpoints[0].Options, results[0]),
                @private = Detail(endpoints[1].Mode, endpoints[1].Options, results[1]),
                embeddings = Detail(endpoints[2].Mode, endpoints[2].Options, results[2]),
            },
            database = new { counts.Documents, counts.Chunks, counts.PendingEmbeddings, counts.PendingReview, counts.Escalations },
            rag = new { rag.Value.MinSimilarityScore, rag.Value.TopK, rag.Value.ChunkSize, rag.Value.ChunkOverlap },
        });
    }

    private static bool IsConfigured(string mode, AiEndpointOptions o) =>
        !string.IsNullOrWhiteSpace(o.BaseUrl) && !string.IsNullOrWhiteSpace(o.Model)
        && (mode != ModelModes.Frontier || !string.IsNullOrWhiteSpace(o.ApiKey));


    private static ProviderDetail Detail(string mode, AiEndpointOptions o, ProbeResult? probe) =>
        new(IsConfigured(mode, o), probe?.Reachable, EndpointPrivacy.IsLocal(o), o.Model, EndpointPrivacy.HostOf(o.BaseUrl),
            !string.IsNullOrWhiteSpace(o.ApiKey), probe?.Error, probe?.Ms, probe?.CheckedAt);
}
