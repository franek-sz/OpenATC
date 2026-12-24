using System.Text.RegularExpressions;

namespace OpenATC.Server.Radio;

/// <summary>What is left of a model's answer when only the radio transmission is wanted.</summary>
public static partial class RadioReply
{
    /// <returns>Null when nothing was transmitted.</returns>
    public static string? Clean(string? text)
    {
        if (text is null) return null;
        text = Thoughts().Replace(text, "");
        // Never shown, even when a model repeats what it was given: the prompt's own markers and all that follows them.
        if (Markers().Match(text) is { Success: true } marker) text = text[..marker.Index];
        text = Whitespace().Replace(text.Replace("**", "").Replace("`", ""), " ").Trim();
        if (text.Length > 1 && text[0] == '"' && text.IndexOf('"', 1) == text.Length - 1) text = text[1..^1].Trim();
        // "(no transmission)": a remark about silence is not a call either.
        return !text.Any(char.IsLetterOrDigit) || (Remark().IsMatch(text) && !IsStatic(text)) ? null : text;
    }

    public static bool IsStatic(string text) => text.StartsWith("[static", StringComparison.OrdinalIgnoreCase);

    /// <summary>Local models may think out loud in the answer itself.</summary>
    [GeneratedRegex(@"<think>.*?(</think>|$)", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Thoughts();

    [GeneratedRegex(@"\[ATC_(EVENT|CONTEXT)\]")]
    private static partial Regex Markers();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^(\[[^\]]*\]|\([^)]*\))$")]
    private static partial Regex Remark();
}
