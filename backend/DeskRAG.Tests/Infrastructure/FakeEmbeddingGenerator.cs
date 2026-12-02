using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace DeskRAG.Tests.Infrastructure;

/// <summary>
/// Deterministic, offline embedding: hashed bag-of-words (feature hashing with signed buckets).
/// Texts that share content words get positive cosine similarity; unrelated texts score ~0.
/// </summary>
public sealed partial class FakeEmbeddingGenerator(bool available = true) : IEmbeddingGenerator<string, Embedding<float>>
{
    public const int Dimensions = 2048;

    private static readonly HashSet<string> StopWords =
    [
        "a", "an", "the", "and", "or", "of", "to", "in", "on", "for", "with", "is", "are", "was", "be", "it", "this",
        "that", "my", "your", "i", "you", "do", "does", "how", "what", "can", "if", "at", "by", "from", "as", "not",
        "after", "when", "will", "should", "which", "who", "why", "me", "we", "our", "about", "there", "has", "have",
    ];

    /// <summary>When false, every call fails like an unreachable server.</summary>
    public bool Available { get; set; } = available;

    public int CallCount;

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref CallCount);
        if (!Available) throw new HttpRequestException("Connection refused (fake embeddings endpoint is offline).");
        var embeddings = values.Select(v => new Embedding<float>(Embed(v))).ToList();
        return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(embeddings));
    }

    public static float[] Embed(string text)
    {
        var vector = new float[Dimensions];
        foreach (Match m in Token().Matches(text.ToLowerInvariant()))
        {
            var token = m.Value;
            if (StopWords.Contains(token)) continue;
            if (token.Length > 3 && token.EndsWith('s')) token = token[..^1];
            var hash = Fnv1a(token);
            vector[hash % Dimensions] += (hash & 0x8000_0000) == 0 ? 1f : -1f;
        }
        var norm = MathF.Sqrt(vector.Sum(x => x * x));
        if (norm > 0) for (var i = 0; i < vector.Length; i++) vector[i] /= norm;
        return vector;
    }

    private static uint Fnv1a(string s)
    {
        var hash = 2166136261u;
        foreach (var c in s) { hash ^= c; hash *= 16777619u; }
        return hash;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Token();

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}
