using System.Text.RegularExpressions;

namespace OpenATC.Server.Speech;

public static partial class Transcript
{
    /// <summary>Removes what models write for sounds that are not words, e.g. "[BLANK_AUDIO]" or "(static)". Null when no words are left.</summary>
    public static string? Clean(string? text)
    {
        if (text is null) return null;
        text = Spaces().Replace(NotWords().Replace(text, " "), " ").Trim();
        return text.Any(char.IsLetterOrDigit) ? text : null;
    }

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*|[♪♫]")]
    private static partial Regex NotWords();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
