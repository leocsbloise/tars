using System.Text.RegularExpressions;

namespace Tars;

internal static partial class WakeGate
{
    // Ordem: frases mais longas primeiro para strip correto.
    private static readonly string[] Phrases =
    [
        "hey tars",
        "ei tars",
        "eae tars",
        "e aí tars",
        "oie tars",
        "oi tars",
        "tars"
    ];

    public static bool IsAddressedToTars(string? transcript)
    {
        if (string.IsNullOrWhiteSpace(transcript))
            return false;

        var normalized = Normalize(transcript);
        return Phrases.Any(phrase => normalized.Contains(phrase, StringComparison.Ordinal));
    }

    public static string StripWakePhrase(string transcript)
    {
        var text = transcript.Trim();
        foreach (var phrase in Phrases.OrderByDescending(p => p.Length))
        {
            var pattern = $@"^\s*{Regex.Escape(phrase)}\b[\s,.:;!\-]*";
            var stripped = Regex.Replace(text, pattern, "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!string.Equals(stripped, text, StringComparison.Ordinal))
            {
                text = stripped.Trim();
                break;
            }
        }

        return string.IsNullOrWhiteSpace(text) ? transcript.Trim() : text;
    }

    private static string Normalize(string value) =>
        CollapseWhitespace().Replace(value.Trim().ToLowerInvariant(), " ");

    [GeneratedRegex(@"\s+")]
    private static partial Regex CollapseWhitespace();
}
