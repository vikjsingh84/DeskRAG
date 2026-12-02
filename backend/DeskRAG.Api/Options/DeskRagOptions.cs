namespace DeskRAG.Api.Options;

/// <summary>Connection settings for one OpenAI-compatible endpoint (cloud or local).</summary>
public class AiEndpointOptions
{
    /// <summary>Base URL including the API version segment, e.g. https://llm.example.com/v1 or http://localhost:8000/v1.</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>API key. Self-hosted OpenAI-compatible servers often accept any value or none.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>Model id exactly as listed by the endpoint's GET /v1/models.</summary>
    public string Model { get; set; } = "";

    /// <summary>Sampling temperature. Leave null for reasoning models that reject the parameter.</summary>
    public float? Temperature { get; set; } = 0.1f;

    public int MaxOutputTokens { get; set; } = 900;

    public int TimeoutSeconds { get; set; } = 90;

    /// <summary>Retries on transient failures. Kept low so an unreachable local server fails fast.</summary>
    public int MaxRetries { get; set; } = 1;

    /// <summary>Overrides automatic local/cloud detection of <see cref="BaseUrl"/> (e.g. for a VPC host with a public-looking name).</summary>
    public bool? TreatAsLocal { get; set; }
}

public sealed class EmbeddingEndpointOptions : AiEndpointOptions
{
    /// <summary>Optional prefix prepended to query texts, for embedding models trained with task prefixes.</summary>
    public string QueryPrefix { get; set; } = "";

    /// <summary>Optional prefix prepended to document texts, for embedding models trained with task prefixes.</summary>
    public string DocumentPrefix { get; set; } = "";

    public int BatchSize { get; set; } = 32;
}

public sealed class AiProvidersOptions
{
    public const string SectionName = "AiProviders";

    /// <summary>
    /// Which chat endpoint answers questions: "frontier" or "private". Empty picks Frontier when it is fully
    /// configured (BaseUrl, Model and ApiKey), otherwise Private.
    /// </summary>
    public string ChatMode { get; set; } = "";

    public AiEndpointOptions Frontier { get; set; } = new();
    public AiEndpointOptions Private { get; set; } = new();
    public EmbeddingEndpointOptions Embeddings { get; set; } = new();
}

public sealed class RagOptions
{
    public const string SectionName = "Rag";

    /// <summary>Chunks whose cosine similarity is below this value never reach the LLM.</summary>
    public double MinSimilarityScore { get; set; } = 0.35;

    public int TopK { get; set; } = 5;

    public int ChunkSize { get; set; } = 900;
    public int ChunkOverlap { get; set; } = 150;
    public int MaxHistoryMessages { get; set; } = 6;

    /// <summary>Web pages larger than this are not imported.</summary>
    public int MaxPageMegabytes { get; set; } = 5;

    /// <summary>How long fetching a web page may take before the import is abandoned.</summary>
    public int FetchTimeoutSeconds { get; set; } = 20;

    /// <summary>
    /// Lets URL imports reach loopback and private-network hosts (an intranet wiki, for example).
    /// Off by default so the server cannot be used to probe its own network.
    /// </summary>
    public bool AllowPrivateNetworkUrls { get; set; }
}

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>SQLite database file. Relative paths resolve against the API content root.</summary>
    public string DatabasePath { get; set; } = "deskrag.db";


    /// <summary>Generates the sample knowledge base into an empty database. Enabled in Development only by default.</summary>
    public bool SeedOnStartup { get; set; }
}

public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>
    /// External OpenID Connect issuer. When set, bearer tokens are validated against its discovery document
    /// and the local sign-in endpoints are disabled.
    /// </summary>
    public string? Authority { get; set; }

    public string Issuer { get; set; } = "deskrag";
    public string Audience { get; set; } = "deskrag-api";

    /// <summary>Claim that carries the DeskRAG role (public, support_agent, hr_admin).</summary>
    public string RoleClaim { get; set; } = "role";

    /// <summary>
    /// HMAC key (at least 32 characters) for locally issued tokens. When empty, a random key is generated once
    /// and stored next to the database, so sessions survive restarts.
    /// </summary>
    public string SigningKey { get; set; } = "";

    public int TokenLifetimeMinutes { get; set; } = 480;

    /// <summary>One-click demo sign-in for each staff role. Never enable outside a demo environment.</summary>
    public bool DemoLogin { get; set; }

    /// <summary>Password accounts. Generate a hash with: dotnet run --project backend/DeskRAG.Api -- hash-password</summary>
    public List<LocalUserOptions> Users { get; set; } = [];
}

public sealed class LocalUserOptions
{
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Role { get; set; } = "";
    public string PasswordHash { get; set; } = "";
}

public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimits";

    public int ChatPerMinute { get; set; } = 20;
    public int UploadsPerTenMinutes { get; set; } = 10;
    public int EscalationsPerHour { get; set; } = 10;
    public int SignInsPerMinute { get; set; } = 10;
}

public sealed class GovernanceOptions
{
    public const string SectionName = "Governance";

    /// <summary>Uploads by these roles wait for a staff review before they are used in answers.</summary>
    /// <remarks>Null means the default (anonymous customers). An empty array disables review.</remarks>
    public string[]? UploadsRequiringReview { get; set; }

    public IReadOnlyList<string> RolesRequiringReview => UploadsRequiringReview ?? ["public"];

    public int EscalationRetentionDays { get; set; } = 90;
    public int ConversationRetentionDays { get; set; } = 30;
    public int AuditRetentionDays { get; set; } = 365;
}

/// <summary>What the assistant supports. Shown in the UI and used in the grounded system prompt.</summary>
public sealed class AssistantOptions
{
    public const string SectionName = "Assistant";

    /// <summary>Product or service the knowledge base covers, e.g. "AeroHub Pro X1".</summary>
    public string ProductName { get; set; } = "AeroHub Pro X1";

    /// <summary>
    /// Starter questions for the empty chat. When empty, the UI uses its built-in samples for the bundled knowledge base.
    /// </summary>
    public List<StarterQuestion> StarterQuestions { get; set; } = [];
}

public sealed class StarterQuestion
{
    public string Text { get; set; } = "";

    /// <summary>Short label shown above the question, e.g. "Help center".</summary>
    public string Tag { get; set; } = "";
}

/// <summary>
/// An OpenAI-compatible embeddings server that DeskRAG starts and stops itself, e.g. one shipped next to the executable.
/// When enabled and AiProviders:Embeddings:BaseUrl / Model are empty, they point at this server.
/// </summary>
public sealed class EmbeddingServerOptions
{
    public const string SectionName = "EmbeddingServer";

    public bool Enabled { get; set; }

    /// <summary>Server executable. Relative paths resolve next to DeskRAG's executable, then inside the bundle.</summary>
    public string Executable { get; set; } = "";

    /// <summary>Model file passed with -m. Resolved like <see cref="Executable"/>.</summary>
    public string ModelFile { get; set; } = "";

    /// <summary>Model id the server reports (passed with --alias) and DeskRAG requests.</summary>
    public string ModelName { get; set; } = "embedding";

    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 8090;

    /// <summary>Extra command-line arguments, e.g. pooling and batch sizes.</summary>
    public string Arguments { get; set; } = "";

    public int StartupTimeoutSeconds { get; set; } = 120;

    public string BaseUrl => $"http://{Host}:{Port}/v1";
}