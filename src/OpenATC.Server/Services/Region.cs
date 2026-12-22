using System.Text.Json.Serialization;

namespace OpenATC.Server.Services;

[JsonConverter(typeof(JsonStringEnumConverter<PhraseologyStyle>))]
public enum PhraseologyStyle { ICAO, ICAO_CA, FAA }

public static class Region
{
    private static readonly string[] FaaPrefixes = ["K", "PA", "PH", "TJ", "TI", "PG"];

    public static bool IsIcaoCode(string? code) =>
        code is { Length: 4 } && char.IsAsciiLetter(code[0]) && code.All(char.IsAsciiLetterOrDigit);

    public static PhraseologyStyle FromAirport(string icao)
    {
        if (FaaPrefixes.Any(p => icao.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return PhraseologyStyle.FAA;
        return icao.StartsWith("C", StringComparison.OrdinalIgnoreCase) ? PhraseologyStyle.ICAO_CA : PhraseologyStyle.ICAO;
    }

    /// <summary>The airport whose controllers the flight is talking to: departure until cruise, then destination.</summary>
    public static string? RelevantAirport(AtcState state, string? nearestAirport)
    {
        var filed = state.Phase >= FlightPhase.DESCENT
            ? state.Destination ?? state.Origin
            : state.Origin;
        return filed ?? (IsIcaoCode(nearestAirport) ? nearestAirport!.ToUpperInvariant() : null);
    }
}
