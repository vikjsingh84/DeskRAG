using System.ClientModel;
using System.ClientModel.Primitives;
using DeskRAG.Api.Options;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OpenAI;

namespace DeskRAG.Api.Ai;

public static class AiRegistration
{
    /// <summary>
    /// Registers two keyed <see cref="IChatClient"/>s ("frontier" and "private") and one embedding generator,
    /// all talking to OpenAI-compatible endpoints via the official OpenAI SDK.
    /// </summary>
    public static IServiceCollection AddDeskRagAi(this IServiceCollection services)
    {
        services.AddKeyedChatClient(ModelModes.Frontier,
                sp => CreateOpenAIClient(Providers(sp).Frontier).GetChatClient(ModelOrPlaceholder(Providers(sp).Frontier)).AsIChatClient())
            .UseOpenTelemetry()
            .UseLogging();

        services.AddKeyedChatClient(ModelModes.Private,
                sp => CreateOpenAIClient(Providers(sp).Private).GetChatClient(ModelOrPlaceholder(Providers(sp).Private)).AsIChatClient())
            .UseOpenTelemetry()
            .UseLogging();

        services.AddEmbeddingGenerator<string, Embedding<float>>(
            sp => CreateOpenAIClient(Providers(sp).Embeddings).GetEmbeddingClient(ModelOrPlaceholder(Providers(sp).Embeddings)).AsIEmbeddingGenerator())
            .UseOpenTelemetry();

        services.AddSingleton<ChatClientResolver>();
        services.AddSingleton<EmbeddingService>();
        return services;
    }

    private static AiProvidersOptions Providers(IServiceProvider sp) =>
        sp.GetRequiredService<IOptions<AiProvidersOptions>>().Value;

    private static string ModelOrPlaceholder(AiEndpointOptions o) =>
        string.IsNullOrWhiteSpace(o.Model) ? "model-not-configured" : o.Model;

    public static OpenAIClient CreateOpenAIClient(AiEndpointOptions o)
    {
        if (!Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out var endpoint))
            throw new InvalidOperationException($"'{o.BaseUrl}' is not a valid absolute BaseUrl for an OpenAI-compatible endpoint.");

        var clientOptions = new OpenAIClientOptions
        {
            Endpoint = endpoint,
            NetworkTimeout = TimeSpan.FromSeconds(Math.Max(5, o.TimeoutSeconds)),
            RetryPolicy = new ClientRetryPolicy(Math.Max(0, o.MaxRetries)),
        };

        // ApiKeyCredential rejects empty strings; local servers ignore the value anyway.
        var key = string.IsNullOrWhiteSpace(o.ApiKey) ? "not-configured" : o.ApiKey;
        return new OpenAIClient(new ApiKeyCredential(key), clientOptions);
    }
}
