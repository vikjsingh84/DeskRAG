namespace DeskRAG.Api.Ingestion;

/// <summary>A chunk plus its character offsets within the source page text.</summary>
public sealed record TextChunk(string Text, int Start, int End);

/// <summary>
/// Splits page text into overlapping chunks, preferring paragraph, then sentence, then word boundaries.
/// Offsets are kept so the Source Inspector can highlight the exact passage inside the page.
/// </summary>
public static class TextChunker
{
    public static IReadOnlyList<TextChunk> Chunk(string text, int chunkSize, int overlap)
    {
        if (chunkSize < 100) throw new ArgumentOutOfRangeException(nameof(chunkSize), "Chunk size must be at least 100 characters.");
        overlap = Math.Clamp(overlap, 0, chunkSize / 2);

        var chunks = new List<TextChunk>();
        if (string.IsNullOrWhiteSpace(text)) return chunks;

        var start = 0;
        while (start < text.Length)
        {
            var end = Math.Min(start + chunkSize, text.Length);
            if (end < text.Length) end = FindBreak(text, start, end);

            Add(chunks, text, start, end);
            if (end >= text.Length) break;

            var next = Math.Max(end - overlap, start + 1);
            // Start the overlap on a word boundary rather than mid-word.
            while (next < end && !char.IsWhiteSpace(text[next - 1])) next++;
            start = next;
        }
        return chunks;
    }

    private static int FindBreak(string text, int start, int hardEnd)
    {
        var minEnd = start + (hardEnd - start) / 2;

        var paragraph = text.LastIndexOf("\n\n", hardEnd - 1, hardEnd - minEnd, StringComparison.Ordinal);
        if (paragraph > minEnd) return paragraph;

        for (var i = hardEnd - 1; i > minEnd; i--)
        {
            if (text[i] is '.' or '!' or '?' or '\n' && (i + 1 >= text.Length || char.IsWhiteSpace(text[i + 1])))
                return i + 1;
        }

        var space = text.LastIndexOf(' ', hardEnd - 1, hardEnd - minEnd);
        return space > minEnd ? space : hardEnd;
    }

    private static void Add(List<TextChunk> chunks, string text, int start, int end)
    {
        while (start < end && char.IsWhiteSpace(text[start])) start++;
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        if (end - start < 20 && chunks.Count > 0) return; // drop tiny trailing fragments already covered by overlap
        if (end > start) chunks.Add(new TextChunk(text[start..end], start, end));
    }
}
