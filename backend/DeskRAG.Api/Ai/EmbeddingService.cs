using DeskRAG.Api.Options;
using DeskRAG.Api.Rag;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Ai;

/// <summary>Wraps the embedding generator with prefixes, batching, and actionable error translation.</summary>
public sealed class EmbeddingService(IServiceProvider services, IOptions<AiProvidersOptions> options)
{
    private EmbeddingEndpointOptions Endpoint => options.Value.Embeddings;

    /// <summary>Identifies which model produced stored vectors, so a model change triggers re-embedding.</summary>
    public string ModelId => string.IsNullOrWhiteSpace(Endpoint.Model) ? "unconfigured" : Endpoint.Model;

    /// <summary>Context line prepended to each chunk before embedding; tickets include their ID so ID queries match.</summary>
    public static string ContextHeader(string sourceType, string title, string pageOrTicketId) =>
        sourceType == "resolved_ticket" ? $"Resolved Ticket #{pageOrTicketId}: {title}"
        : SourceLocator.IsPageNumber(pageOrTicketId) ? title
        : $"{title} — {pageOrTicketId}";

    public async Task<float[]> EmbedQueryAsync(string query, CancellationToken ct)
    {
        var vectors = await EmbedAsync([Endpoint.QueryPrefix + query], ct);
        return vectors[0];
    }

    /// <summary>Embeds document chunks. A context header (see <see cref="ContextHeader"/>) is prepended so short chunks keep their context.</summary>
    public async Task<IReadOnlyList<float[]>> EmbedDocumentsAsync(IReadOnlyList<(string Title, string Text)> chunks, CancellationToken ct)
    {
        var inputs = chunks.Select(c => $"{Endpoint.DocumentPrefix}{c.Title}\n{c.Text}").ToList();
        var results = new List<float[]>(inputs.Count);
        var batch = Math.Max(1, Endpoint.BatchSize);
        for (var i = 0; i < inputs.Count; i += batch)
            results.AddRange(await EmbedAsync(inputs.Skip(i).Take(batch).ToList(), ct));
        return results;
    }

    private async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(Endpoint.Model))
            throw AiErrorDescriber.NotConfigured(AiErrorDescriber.Embeddings, Endpoint, "Model");
        try
        {
            var generator =services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();
            var generated = await generator.GenerateAsync(inputs, cancellationToken: ct);
            if (generated.Count != inputs.Count)
                throw new InvalidOperationException($"Embeddings endpoint returned {generated.Count} vectors for {inputs.Count} inputs.");
            return generated.Select(e => e.Vector.ToArray()).ToList();
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("BaseUrl", StringComparison.Ordinal))
        {
            throw AiErrorDescriber.NotConfigured(AiErrorDescriber.Embeddings, Endpoint, "BaseUrl");
        }
        catch (Exception ex) when (ex is not AiServiceException && !ct.IsCancellationRequested)
        {
            throw AiErrorDescriber.Describe(ex, AiErrorDescriber.Embeddings, Endpoint);
        }
    }
}
