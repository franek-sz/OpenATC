using System.Text.Json;
using System.Text.Json.Serialization;
using OpenATC.Server.Services;

namespace OpenATC.Server.Voice;

/// <param name="Model">Folder name of an installed voice.</param>
/// <param name="Speaker">Which person, for voices that hold many.</param>
/// <param name="Pitch">1 is the voice as recorded.</param>
public sealed record ControllerVoice(string Model, int Speaker = 0, double Pitch = 1);

/// <param name="Language">The voice's own language, which English replaces.</param>
/// <param name="Sounds">English phoneme to the voice's nearest own one; empty leaves it out.</param>
public sealed record VoiceAccent(string Language, Dictionary<string, string> Sounds);

/// <summary>data/voices.json: who speaks for each position in each region.</summary>
public sealed class VoiceCatalog
{
    private const string DefaultCast = "GB";

    [JsonInclude, JsonRequired] internal List<CastRegion> Regions { get; init; } = [];
    [JsonInclude, JsonRequired] internal Dictionary<string, Dictionary<ControllerRole, ControllerVoice>> Casts { get; init; } = [];
    [JsonInclude, JsonRequired] internal Dictionary<string, VoiceAccent> Accents { get; init; } = [];

    internal sealed record CastRegion(string[] Prefixes, string Cast);

    public static VoiceCatalog Load() => JsonSerializer.Deserialize<VoiceCatalog>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "voices.json")),
        new JsonSerializerOptions(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip })!;

    /// <summary>The voices that suit a position, best first, so a region whose voice is not installed still gets one.</summary>
    public IEnumerable<ControllerVoice> For(ControllerRole role, string? airport, bool regionalAccents)
    {
        var local = Regions.FirstOrDefault(r => airport is not null && r.Prefixes.Any(p => airport.StartsWith(p, StringComparison.OrdinalIgnoreCase)))?.Cast ?? DefaultCast;
        if (!regionalAccents && local != "US") local = DefaultCast;
        // Nobody has introduced themselves yet.
        if (role == ControllerRole.Unknown) role = ControllerRole.Tower;
        return new[] { local, DefaultCast }.Concat(Casts.Keys).Distinct().Select(cast => Casts[cast][role]);
    }

    public VoiceAccent? AccentOf(string model) =>
        Accents.FirstOrDefault(a => model.StartsWith(a.Key, StringComparison.OrdinalIgnoreCase)).Value;
}
