using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OpenATC.Server.Navigation;
using OpenATC.Server.Services;
using OpenATC.Server.Voice;

namespace OpenATC.Server.Speech;

/// <param name="Words">Names and terms the pilot is likely to say, for models that can be told to expect words.</param>
/// <param name="Description">The same as a short text, for models that take a hint in words.</param>
public sealed record SpeechHints(IReadOnlyList<string> Words, string Description);

/// <summary>What this pilot is likely to say on this flight.</summary>
public sealed partial class FlightVocabulary(AtcStateMachine atc, AirportDirectory airports)
{
    /// <summary>Every further word makes it a little likelier that one is heard which was not said.</summary>
    private const int MostFixes = 40;

    private static readonly string[] Terms =
    [
        "QNH", "altimeter", "squawk", "flight level", "altitude", "heading", "runway", "taxi", "taxiway", "stand", "gate", "pushback", "start-up",
        "line up and wait", "holding point", "holding short", "hold short", "ready for departure", "cleared for take-off", "cleared to land",
        "go around", "IFR clearance", "information", "wilco", "roger", "affirm", "unable", "niner", "decimal", "mayday", "pan-pan",
        "Delivery", "Ground", "Tower", "Departure", "Approach", "Radar",
    ];

    public SpeechHints Current()
    {
        var (state, _, telemetry, plan) = atc.Snapshot();
        var nearest = telemetry is null ? null : airports.Nearest(telemetry);
        var layouts = new[] { state.Origin, state.Destination, nearest }.Distinct().Select(airports.Cached).OfType<AirportLayout>().ToList();
        return Create(state, plan, layouts);
    }

    /// <summary>
    /// Leaves out numbers on purpose. A model that expects the assigned runway or squawk hears it even when the pilot reads
    /// back another one, and that mistake is what ATC has to catch.
    /// </summary>
    internal static SpeechHints Create(AtcState state, FlightPlan? plan, IReadOnlyList<AirportLayout> layouts)
    {
        string?[] stations = [state.Controller?.Name, state.PreviousController?.Name, .. layouts.SelectMany(a => a.Frequencies).Select(f => f.Name)];
        string?[] procedures = [plan?.Sid, plan?.Star, .. plan?.Fixes.Select(f => f.Ident).Where(i => i.Length == 5).Take(MostFixes) ?? []];
        var names = new[] { state.Callsign is { } callsign ? RadioSpeechNormalizer.AirlineOf(callsign) : null }
            .Concat(layouts.Select(a => a.Name)).Concat(stations).Concat(procedures)
            .Select(Speakable).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var description = new StringBuilder("Air traffic control radio, a pilot calling");
        if (state.Controller is { } controller) description.Append(' ').Append(controller.Name);
        description.Append('.');
        if (state.Callsign is not null) description.Append($" Callsign {state.Callsign}.");
        if (layouts.Count > 0) description.Append($" Airports {string.Join(", ", layouts.Select(a => $"{a.Name} ({a.Icao})"))}.");
        // All of them: naming only the assigned one would suggest it.
        if (layouts.SelectMany(a => a.Runways).SelectMany(r => r.Ends).Select(e => e.Name).Distinct().ToList() is { Count: > 0 } runways)
            description.Append($" Runways {string.Join(", ", runways)}.");
        if (procedures.Select(Speakable).OfType<string>().Distinct().Take(12).ToList() is { Count: > 0 } fixes)
            description.Append($" Fixes {string.Join(", ", fixes)}.");
        description.Append(" Squawk, QNH, flight level, niner, decimal, holding point, line up and wait, wilco.");
        return new([.. names, .. Terms.Except(names, StringComparer.OrdinalIgnoreCase)], description.ToString());
    }

    /// <summary>"SOXER7G" becomes "Soxer" and "KRAKÓW TOWER 2" becomes "Krakow Tower". Null when no word is left.</summary>
    private static string? Speakable(string? name)
    {
        if (name is null) return null;
        var plain = new StringBuilder();
        foreach (var c in name.Replace('ł', 'l').Replace('Ł', 'L').Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(c);
        // The letter behind the number of a procedure is no word either.
        var words = Words().Matches(plain.ToString()).Select(m => m.Value).Where(w => w.Length > 2)
            .Select(w => w == w.ToUpperInvariant() ? char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant() : w);
        return string.Join(' ', words) is { Length: > 0 } text ? text : null;
    }

    [GeneratedRegex("[A-Za-z]+")]
    private static partial Regex Words();
}
