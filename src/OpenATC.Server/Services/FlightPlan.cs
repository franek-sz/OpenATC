using System.Globalization;
using System.Text.Json;
using OpenATC.Server.Navigation;

namespace OpenATC.Server.Services;

public sealed record PlanFix(string Ident, double Latitude, double Longitude);

public sealed record FlightPlan
{
    public required string Origin { get; init; }
    public required string Destination { get; init; }
    public string? Callsign { get; init; }
    public string? AircraftType { get; init; }
    public string? OriginRunway { get; init; }
    public string? DestinationRunway { get; init; }
    public string? Route { get; init; }
    public string? Sid { get; init; }
    public string? Star { get; init; }
    public int? CruiseAltitudeFt { get; init; }
    public PlanFix? TopOfDescent { get; init; }
    public IReadOnlyList<PlanFix> Fixes { get; init; } = [];

    /// <summary>Reads SimBrief's JSON, which gives every number as text and writes missing values as {}.</summary>
    public static FlightPlan? FromSimBrief(JsonElement ofp)
    {
        var origin = Text(ofp, "origin", "icao_code");
        var destination = Text(ofp, "destination", "icao_code");
        if (!Region.IsIcaoCode(origin) || !Region.IsIcaoCode(destination)) return null;

        var fixes = new List<PlanFix>();
        PlanFix? topOfDescent = null;
        string? sid = null, star = null;
        foreach (var item in Items(ofp, "navlog", "fix"))
        {
            if (Text(item, "ident") is not { } ident || Number(item, "pos_lat") is not { } lat || Number(item, "pos_long") is not { } lon) continue;
            var fix = new PlanFix(ident, lat, lon);
            if (ident == "TOD") topOfDescent = fix;
            else if (ident != "TOC") fixes.Add(fix);

            if (Text(item, "is_sid_star") != "1" || Text(item, "via_airway") is not { } procedure) continue;
            if (Text(item, "stage") == "CLB") sid ??= procedure;
            else star = procedure;
        }

        return new FlightPlan
        {
            Origin = origin!.ToUpperInvariant(),
            Destination = destination!.ToUpperInvariant(),
            Callsign = Text(ofp, "atc", "callsign"),
            AircraftType = Text(ofp, "aircraft", "icaocode") ?? Text(ofp, "aircraft", "icao_code"),
            OriginRunway = AirportLayout.NormalizeRunway(Text(ofp, "origin", "plan_rwy")),
            DestinationRunway = AirportLayout.NormalizeRunway(Text(ofp, "destination", "plan_rwy")),
            Route = Text(ofp, "general", "route"),
            Sid = sid,
            Star = star,
            CruiseAltitudeFt = (int?)Number(ofp, "general", "initial_altitude"),
            TopOfDescent = topOfDescent,
            Fixes = fixes,
        };
    }

    private static JsonElement? Find(JsonElement element, params string[] path)
    {
        foreach (var name in path)
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element)) return null;
        return element;
    }

    private static string? Text(JsonElement element, params string[] path) => Find(element, path) switch
    {
        { ValueKind: JsonValueKind.String } value when value.GetString() is { Length: > 0 } text => text,
        { ValueKind: JsonValueKind.Number } value => value.GetRawText(),
        _ => null,
    };

    private static double? Number(JsonElement element, params string[] path) =>
        double.TryParse(Text(element, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>A list with a single entry arrives as that entry alone.</summary>
    private static IEnumerable<JsonElement> Items(JsonElement element, params string[] path) => Find(element, path) switch
    {
        { ValueKind: JsonValueKind.Array } list => list.EnumerateArray(),
        { ValueKind: JsonValueKind.Object } single => [single],
        _ => [],
    };
}
