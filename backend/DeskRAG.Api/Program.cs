using DeskRAG.Api.Ai;
using DeskRAG.Api.Auth;
using DeskRAG.Api.Data;
using DeskRAG.Api.Endpoints;
using DeskRAG.Api.Ingestion;
using DeskRAG.Api.Options;
using DeskRAG.Api.Rag;
using DeskRAG.Api.Seed;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Http.Features;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

// `dotnet run -- hash-password <password>` prints a hash for Auth:Users[n]:PasswordHash.
if (args is ["hash-password", var plain, ..])
{
    Console.WriteLine(PasswordHasher.Hash(plain));
    return;
}

// `dotnet DeskRAG.Api.dll --healthcheck` is the container HEALTHCHECK (the runtime image has no curl).
if (args is ["--healthcheck", ..])
{
    var port = Environment.GetEnvironmentVariable("DESKRAG_HEALTHCHECK_PORT") ?? "8080";
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try
    {
        using var response = await http.GetAsync($"http://127.0.0.1:{port}/api/health/ready");
        Environment.Exit(response.IsSuccessStatusCode ? 0 : 1);
    }
    catch (Exception)
    {
        Environment.Exit(1);
    }
}

// The single-file bundle (publish.ps1) carries the frontend as embedded resources.
var bundled = typeof(Program).Assembly.GetManifestResourceNames()
    .Contains("Microsoft.Extensions.FileProviders.Embedded.Manifest.xml");

// The bundle and Windows services resolve appsettings.json and relative data paths against the executable's
// folder, whatever the working directory (a Windows service starts in System32). The bundle uses the real .exe
// folder, not AppContext.BaseDirectory, which points at the self-extraction folder when files are bundled.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = bundled
        ? Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory
        : Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null,
});
// Both are no-ops unless the app is actually running as a Windows service or a systemd unit.
builder.Services.AddWindowsService(o => o.ServiceName = "DeskRAG");
builder.Services.AddSystemd();
var config = builder.Configuration;

builder.Services.Configure<AiProvidersOptions>(config.GetSection(AiProvidersOptions.SectionName));
builder.Services.Configure<RagOptions>(config.GetSection(RagOptions.SectionName));
builder.Services.Configure<StorageOptions>(config.GetSection(StorageOptions.SectionName));
builder.Services.Configure<AuthOptions>(config.GetSection(AuthOptions.SectionName));
builder.Services.Configure<RateLimitOptions>(config.GetSection(RateLimitOptions.SectionName));
builder.Services.Configure<GovernanceOptions>(config.GetSection(GovernanceOptions.SectionName));
builder.Services.Configure<AssistantOptions>(config.GetSection(AssistantOptions.SectionName));
builder.Services.Configure<EmbeddingServerOptions>(config.GetSection(EmbeddingServerOptions.SectionName));

// A bundled embeddings server stands in for AiProviders:Embeddings unless that endpoint is configured explicitly.
var embeddingServer = config.GetSection(EmbeddingServerOptions.SectionName).Get<EmbeddingServerOptions>() ?? new();
if (embeddingServer.Enabled)
{
    var overrides = new Dictionary<string, string?>();
    if (string.IsNullOrWhiteSpace(config["AiProviders:Embeddings:BaseUrl"])) overrides["AiProviders:Embeddings:BaseUrl"] = embeddingServer.BaseUrl;
    if (string.IsNullOrWhiteSpace(config["AiProviders:Embeddings:Model"])) overrides["AiProviders:Embeddings:Model"] = embeddingServer.ModelName;
    if (overrides.Count > 0) config.AddInMemoryCollection(overrides);
}

// AI: two keyed IChatClients ("frontier", "private") plus an OpenAI-compatible embedding generator.
builder.Services.AddDeskRagAi();

// Identity, authorization and abuse protection.
builder.Services.AddDeskRagAuth();
builder.Services.AddDeskRagRateLimiting();

// Storage + RAG pipeline.
builder.Services.AddSingleton<SqliteConnectionFactory>();
builder.Services.AddSingleton<DatabaseInitializer>();
builder.Services.AddSingleton<KnowledgeBaseVersion>();
builder.Services.AddSingleton<DocumentRepository>();
builder.Services.AddSingleton<ChunkRepository>();
builder.Services.AddSingleton<EscalationRepository>();
builder.Services.AddSingleton<AuditRepository>();
builder.Services.AddSingleton<ConversationRepository>();
builder.Services.AddSingleton<EmbeddingBackfillService>();
builder.Services.AddSingleton<IngestionService>();
builder.Services.AddSingleton<VectorIndex>();
builder.Services.AddSingleton<RetrievalService>();
builder.Services.AddSingleton<RagChatService>();
builder.Services.AddSingleton<SeedService>();
builder.Services.AddSingleton<ProviderProbeService>();
WebPageImporter.Register(builder.Services);
// The embeddings server starts first so it can load while migrations and seeding run.
if (embeddingServer.Enabled) builder.Services.AddHostedService<EmbeddingServerHost>();
builder.Services.AddHostedService<StartupInitializer>();
builder.Services.AddHostedService<EmbeddingBackfillWorker>();
builder.Services.AddSingleton<RetentionService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RetentionService>());

builder.Services.AddHttpClient("probe", c => c.Timeout = TimeSpan.FromSeconds(3));
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = Problems.AddTraceId);
builder.Services.AddExceptionHandler<AiExceptionHandler>();

// Observability: traces and metrics for HTTP, outbound model calls, retrieval and generation.
// Exported over OTLP only when OTEL_EXPORTER_OTLP_ENDPOINT is set.
var otel = builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("deskrag-api"))
    .WithTracing(t => t
        .AddSource(DeskRagTelemetry.Name, "Experimental.Microsoft.Extensions.AI")
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation())
    .WithMetrics(m => m
        .AddMeter(DeskRagTelemetry.Name, "Experimental.Microsoft.Extensions.AI")
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation());
if (!string.IsNullOrWhiteSpace(config["OTEL_EXPORTER_OTLP_ENDPOINT"])) otel.UseOtlpExporter();

var allowedOrigins = config.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:5173", "http://127.0.0.1:5173"];
builder.Services.AddCors(o => o.AddPolicy("frontend", p => p
    .WithOrigins(allowedOrigins)
    .AllowAnyMethod()
    .WithHeaders("Content-Type", "Authorization")
    .WithExposedHeaders("Retry-After")));

// Behind a reverse proxy, trust X-Forwarded-* so rate limits see real client addresses and HTTPS is detected.
var trustProxy = config.GetValue("Hosting:TrustForwardedHeaders", false);
if (trustProxy)
{
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
    });
}

var app = builder.Build();

if (trustProxy) app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();

if (!app.Environment.IsDevelopment() && config.GetValue("Hosting:EnforceHttps", true))
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.Use((context, next) =>
{
    var h = context.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h.XFrameOptions = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    if (!context.Request.Path.StartsWithSegments("/api"))
        h.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'";
    return next(context);
});

app.UseCors("frontend");
app.UseAuthentication();
app.UseCallerResolution();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGroup("/api")
    .MapConfigEndpoints()
    .MapAuthEndpoints()
    .MapChatEndpoints()
    .MapDocumentEndpoints()
    .MapEscalationEndpoints()
    .MapHealthEndpoints();

// Serve the built frontend: embedded in the single-file bundle, or a wwwroot folder next to the API (container).
if (bundled)
    app.Environment.WebRootFileProvider = new Microsoft.Extensions.FileProviders.ManifestEmbeddedFileProvider(typeof(Program).Assembly, "wwwroot");
if (app.Environment.WebRootFileProvider.GetFileInfo("index.html").Exists)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.MapFallbackToFile("index.html");
}
else
{
    app.MapGet("/", () => Results.Redirect("/api/health")).ExcludeFromDescription();
}

// Unknown API routes are a JSON 404, never the single-page app's index.html.
app.MapFallback("/api/{**path}", () => Problems.NotFound("API route")).ExcludeFromDescription();

app.Run();

public partial class Program;
