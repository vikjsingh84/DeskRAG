using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace DeskRAG.Api.Rag;

/// <summary>
/// Application metrics and traces. Names follow OpenTelemetry conventions; nothing here contains question text,
/// document text or personal data, only counts, durations and low-cardinality tags.
/// </summary>
public static class DeskRagTelemetry
{
    public const string Name = "DeskRAG";

    public static readonly ActivitySource Source = new(Name);
    private static readonly Meter Meter = new(Name);

    private static readonly Counter<long> ChatRequests = Meter.CreateCounter<long>(
        "deskrag.chat.requests", description: "Questions answered, by model mode and outcome.");
    private static readonly Histogram<double> RetrievalDuration = Meter.CreateHistogram<double>(
        "deskrag.retrieval.duration", unit: "ms", description: "Query embedding plus vector and keyword search.");
    private static readonly Histogram<double> GenerationDuration = Meter.CreateHistogram<double>(
        "deskrag.generation.duration", unit: "ms", description: "Chat-completion latency, by model mode.");
    private static readonly Counter<long> Tokens = Meter.CreateCounter<long>(
        "deskrag.generation.tokens", unit: "{token}", description: "Tokens reported by the chat endpoint.");
    private static readonly Counter<long> Uploads = Meter.CreateCounter<long>(
        "deskrag.uploads", description: "Pages added by URL, by result.");
    private static readonly Counter<long> Escalations = Meter.CreateCounter<long>(
        "deskrag.escalations", description: "Hand-offs to a human agent, by reason.");

    public static void RecordChat(string mode, string outcome) =>
        ChatRequests.Add(1, new("mode", mode), new("outcome", outcome));

    public static void RecordRetrieval(double ms, int passed) =>
        RetrievalDuration.Record(ms, new KeyValuePair<string, object?>("passed", passed > 0));

    public static void RecordGeneration(string mode, double ms, long? input, long? output)
    {
        GenerationDuration.Record(ms, new KeyValuePair<string, object?>("mode", mode));
        if (input is > 0) Tokens.Add(input.Value, new("mode", mode), new("direction", "input"));
        if (output is > 0) Tokens.Add(output.Value, new("mode", mode), new("direction", "output"));
    }

    public static void RecordUpload(string result) => Uploads.Add(1, new KeyValuePair<string, object?>("result", result));

    public static void RecordEscalation(string? reason) =>
        Escalations.Add(1, new KeyValuePair<string, object?>("reason", reason ?? "manual"));
}
