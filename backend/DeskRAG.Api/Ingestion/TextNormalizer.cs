using System.Text;
using System.Text.RegularExpressions;

namespace DeskRAG.Api.Ingestion;

public static partial class TextNormalizer
{
    /// <summary>Normalises line endings and whitespace; keeps paragraph breaks for chunk boundaries.</summary>
    public static string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var s = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace(' ', ' ');
        s = HorizontalWhitespace().Replace(s, " ");
        var sb = new StringBuilder(s.Length);
        foreach (var line in s.Split('\n')) sb.Append(line.Trim()).Append('\n');
        s = ExcessBlankLines().Replace(sb.ToString(), "\n\n");
        return s.Trim();
    }

    [GeneratedRegex(@"[ \t\f\v]+")]
    private static partial Regex HorizontalWhitespace();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ExcessBlankLines();
}
