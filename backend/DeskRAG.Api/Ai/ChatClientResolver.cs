using DeskRAG.Api.Options;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Ai;

public sealed record ResolvedChatClient(string Mode, IChatClient Client, AiEndpointOptions Endpoint);

/// <summary>Maps a model mode to its keyed <see cref="IChatClient"/> registration.</summary>
public sealed class ChatClientResolver(IServiceProvider services, IOptions<AiProvidersOptions> options)
{
    public ResolvedChatClient Resolve(string mode)
    {
        if (!ModelModes.TryNormalize(mode, out var normalized))
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Mode must be 'frontier' or 'private'.");

        var endpoint = normalized == ModelModes.Private ? options.Value.Private : options.Value.Frontier;
        if (string.IsNullOrWhiteSpace(endpoint.Model))
            throw AiErrorDescriber.NotConfigured(normalized, endpoint, "Model");
        try
        {
            var client = services.GetRequiredKeyedService<IChatClient>(normalized);
            return new ResolvedChatClient(normalized, client, endpoint);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("BaseUrl", StringComparison.Ordinal))
        {
            throw AiErrorDescriber.NotConfigured(normalized, endpoint, "BaseUrl");
        }
    }
}
