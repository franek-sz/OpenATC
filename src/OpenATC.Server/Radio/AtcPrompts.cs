using OpenATC.Server.Services;

namespace OpenATC.Server.Radio;

/// <summary>The same rules every other chat client gets, read from the prompts folder. Edits apply from the next call.</summary>
public sealed class AtcPrompts
{
    private const string Introduction = "You are air traffic control for one pilot flying a simulator. The chat is the radio: "
        + "everything you write is transmitted. Follow the OpenATC instructions exactly.";

    /// <summary>Null when the prompts are missing.</summary>
    public string? Folder { get; } = Repository.Find(Path.Combine("prompts", "atc-core.md")) is { } file ? Path.GetDirectoryName(file) : null;

    /// <param name="style">Leaves out the phraseology of the other region. Null includes both, for a prompt that must last the whole flight.</param>
    public string Build(PhraseologyStyle? style = null)
    {
        if (Folder is null) throw new BrainException("The prompts folder of OpenATC is missing.");
        var files = new List<string> { "AGENTS.md", "atc-core.md" };
        if (style is not PhraseologyStyle.FAA) files.Add("phraseology-icao.md");
        if (style is null or PhraseologyStyle.FAA) files.Add("phraseology-faa.md");
        return string.Join("\n\n", files.Select(f => File.ReadAllText(Path.Combine(Folder, f)).Trim()).Prepend(Introduction));
    }
}
