using DeskRAG.Api.Options;

namespace DeskRAG.Api.Ai;

/// <summary>The two keyed <c>IChatClient</c> registrations.</summary>
public static class ModelModes
{
    public const string Frontier = "frontier";
    public const string Private = "private";

    public static readonly IReadOnlyList<string> All = [Frontier, Private];

    public static bool TryNormalize(string? value, out string mode)
    {
        mode = (value ?? Frontier).Trim().ToLowerInvariant() switch
        {
            "" or "frontier" or "cloud" => Frontier,
            "private" or "local" => Private,
            _ => "",
        };
        return mode.Length > 0;
    }

    public static string DisplayName(string mode) => mode == Private ? "Private" : "Frontier";

    /// <summary>The endpoint that answers questions: AiProviders:ChatMode, or Frontier when it is fully configured, else Private.</summary>
    public static string Active(AiProvidersOptions o)
    {
        if (!string.IsNullOrWhiteSpace(o.ChatMode) && TryNormalize(o.ChatMode, out var configured)) return configured;
        var f = o.Frontier;
        return !string.IsNullOrWhiteSpace(f.BaseUrl) && !string.IsNullOrWhiteSpace(f.Model) && !string.IsNullOrWhiteSpace(f.ApiKey)
            ? Frontier : Private;
    }
}
