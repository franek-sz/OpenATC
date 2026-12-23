using System.Text.Json.Serialization;

namespace OpenATC.Server.Services;

[JsonConverter(typeof(JsonStringEnumConverter<FlightPhase>))]
public enum FlightPhase
{
    PREFLIGHT, CLEARANCE, PUSH_START, TAXI_OUT, HOLD_SHORT, TAKEOFF, DEPARTURE,
    ENROUTE, DESCENT, APPROACH, FINAL, LANDED_TAXI_IN, PARKED,
}

/// <summary>A controller position and the frequency it works, e.g. "Warsaw Tower" on 118.300.</summary>
public sealed record ControllerStation(string Name, int Khz)
{
    public ControllerRole Role => RoleOf(Name);

    public static ControllerRole RoleOf(string name)
    {
        return Has("DELIVERY", "CLEARANCE") ? ControllerRole.Delivery
            : Has("GROUND", "APRON") ? ControllerRole.Ground
            : Has("TOWER") ? ControllerRole.Tower
            : Has("DEPARTURE") ? ControllerRole.Departure
            : Has("APPROACH", "ARRIVAL", "DIRECTOR") ? ControllerRole.Approach
            : Has("CENTER", "CENTRE", "CONTROL", "RADAR") ? ControllerRole.Center
            : ControllerRole.Unknown;

        bool Has(params string[] words) => words.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
    }
}

[JsonConverter(typeof(JsonStringEnumConverter<ControllerRole>))]
public enum ControllerRole { Unknown, Delivery, Ground, Tower, Departure, Approach, Center }

/// <summary>What ATC has told this flight so far.</summary>
public sealed record AtcState
{
    public FlightPhase Phase { get; init; } = FlightPhase.PREFLIGHT;
    public string? Callsign { get; init; }
    public string? AircraftType { get; init; }
    public string? Origin { get; init; }
    public string? Destination { get; init; }

    /// <summary>Who the pilot must be talking to. Null until first contact is established.</summary>
    public ControllerStation? Controller { get; init; }
    public ControllerStation? PreviousController { get; init; }

    public int? ClearedAltitudeFt { get; init; }
    public int? CruiseAltitudeFt { get; init; }
    public string? Runway { get; init; }
    public string? Gate { get; init; }
    public string? Squawk { get; init; }
    public string? Route { get; init; }
    public string? LastClearance { get; init; }
}
