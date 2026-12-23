using System.Text;

namespace OpenATC.Server.Voice;

/// <summary>
/// Teaches a foreign voice to read English. Two things are needed: the pronunciation rules named in the model file are
/// switched to English, and each English sound the voice was never trained on is pointed at its nearest own sound.
/// </summary>
public static class EnglishAccent
{
    /// <summary>Changes the installed voice in place and returns the sound table to use with it. Safe to repeat.</summary>
    public static string Prepare(string modelFile, string tokensFile, VoiceAccent accent)
    {
        var output = Path.Combine(Path.GetDirectoryName(tokensFile)!, "tokens.english.txt");
        // The table is written last, so finding one means the large model file needs no second look.
        if (!File.Exists(output)) UseEnglishRules(modelFile, accent.Language);

        var ids = File.ReadLines(tokensFile).Select(line => line.TrimEnd('\r'))
            // The sound itself can be a space, so split at the last one.
            .Where(line => line.LastIndexOf(' ') > 0)
            .Select(line => (Sound: line[..line.LastIndexOf(' ')], Id: line[(line.LastIndexOf(' ') + 1)..])).ToList();
        var idOf = ids.ToDictionary(t => t.Sound, t => t.Id);
        var mapped = new StringBuilder();
        foreach (var (sound, id) in ids)
        {
            var replacement = accent.Sounds.GetValueOrDefault(sound, sound);
            if (replacement.Length == 0) continue;
            mapped.Append(sound).Append(' ').Append(idOf.GetValueOrDefault(replacement, id)).Append('\n');
        }

        File.WriteAllText(output, mapped.ToString());
        return output;
    }

    /// <summary>The model stores its language as a "voice" entry: two protobuf strings, each with tag and length in front.</summary>
    private static void UseEnglishRules(string modelFile, string language)
    {
        var entry = "\n\u0005voice\u0012\u0002"u8.ToArray();
        var from = Encoding.ASCII.GetBytes(language);
        var english = "en"u8.ToArray();
        if (from.Length != english.Length) throw new InvalidDataException($"Unsupported voice language \"{language}\".");

        var bytes = File.ReadAllBytes(modelFile);
        var found = new List<int>();
        var alreadyEnglish = false;
        for (var at = 0; bytes.AsSpan(at).IndexOf(entry) is >= 0 and var offset;)
        {
            at += offset + entry.Length;
            if (at + 2 > bytes.Length) break;
            if (bytes.AsSpan(at, 2).SequenceEqual(from)) found.Add(at);
            else if (bytes.AsSpan(at, 2).SequenceEqual(english)) alreadyEnglish = true;
        }
        if (found.Count == 0)
        {
            if (alreadyEnglish) return;
            throw new InvalidDataException("The voice does not name its language, so it cannot be switched to English.");
        }

        using var file = File.Open(modelFile, FileMode.Open, FileAccess.Write);
        foreach (var at in found)
        {
            file.Position = at;
            file.Write(english);
        }
    }
}
