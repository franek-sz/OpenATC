using System.Text.RegularExpressions;
using OpenATC.Server.Navigation;
using OpenATC.Server.SimConnect;

namespace OpenATC.Server.Services;

/// <summary>What ATC just said, as reported by the model. Omitted fields are unchanged.</summary>
public sealed record AtcUpdate
{
    public FlightPhase? Phase { get; init; }
    public string? Controller { get; init; }
    public string? HandoffController { get; init; }
    public double? HandoffFrequencyMhz { get; init; }
    public string? Callsign { get; init; }
    public string? AircraftType { get; init; }
    public string? Origin { get; init; }
    public string? Destination { get; init; }
    public int? ClearedAltitudeFt { get; init; }
    public int? CruiseAltitudeFt { get; init; }
    public string? Runway { get; init; }
    public string? Gate { get; init; }
    public string? Squawk { get; init; }
    public string? Route { get; init; }
    public string? Clearance { get; init; }

    public bool IsHandoff => HandoffController is not null || HandoffFrequencyMhz is not null;
    public bool IsHandoffOnly => IsHandoff &&
        this == new AtcUpdate { HandoffController = HandoffController, HandoffFrequencyMhz = HandoffFrequencyMhz };
}

public sealed record UpdateResult(bool Applied, AtcState State, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);

public sealed record AtcSnapshot(AtcState State, GateResult Gate, AircraftTelemetry? Telemetry, FlightPlan? Plan);

/// <summary>Owns the flight's ATC state. Every change must come from a controller the pilot can currently hear.</summary>
public sealed partial class AtcStateMachine(ISimConnectClient sim, AirportDirectory airports, OpenAtcOptions options, ILogger<AtcStateMachine> logger)
{
    private readonly Lock _lock = new();
    private AtcState _state = new();
    private FlightPlan? _plan;

    public AtcSnapshot Snapshot()
    {
        lock (_lock)
        {
            var telemetry = sim.Telemetry;
            return new(_state, Check(telemetry), telemetry, _plan);
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _state = new AtcState();
            _plan = null;
        }
        logger.LogInformation("ATC state cleared for a new flight");
    }

    /// <summary>Filing a plan is paperwork rather than a radio call, so it works on any frequency.</summary>
    public void LoadPlan(FlightPlan plan)
    {
        lock (_lock)
        {
            _plan = plan;
            _state = _state with
            {
                Origin = plan.Origin,
                Destination = plan.Destination,
                Callsign = plan.Callsign ?? _state.Callsign,
                AircraftType = plan.AircraftType ?? _state.AircraftType,
                CruiseAltitudeFt = plan.CruiseAltitudeFt ?? _state.CruiseAltitudeFt,
            };
        }
        logger.LogInformation("Flight plan loaded: {Origin} to {Destination}", plan.Origin, plan.Destination);
    }

    /// <summary>The airport the flight is dealing with right now, if its layout has been read.</summary>
    private AirportLayout? RelevantAirport(AtcState state, AircraftTelemetry telemetry) =>
        airports.Cached(Region.RelevantAirport(state, airports.Nearest(telemetry)));

    /// <summary>Applies the whole update, or nothing if any part of it is invalid.</summary>
    public UpdateResult Apply(AtcUpdate update)
    {
        update = BlankToNull(update);
        lock (_lock)
        {
            var telemetry = sim.Telemetry;
            var gate = Check(telemetry);
            if (RejectByGate(update, gate) is { } refusal) return new(false, _state, [refusal], []);

            var errors = new List<string>();
            var warnings = new List<string>();
            var next = _state with
            {
                Phase = update.Phase ?? _state.Phase,
                Callsign = update.Callsign ?? _state.Callsign,
                AircraftType = update.AircraftType?.ToUpperInvariant() ?? _state.AircraftType,
                Origin = Airport(update.Origin, "origin", errors) ?? _state.Origin,
                Destination = Airport(update.Destination, "destination", errors) ?? _state.Destination,
                ClearedAltitudeFt = Altitude(update.ClearedAltitudeFt, "cleared_altitude_ft", errors) ?? _state.ClearedAltitudeFt,
                CruiseAltitudeFt = Altitude(update.CruiseAltitudeFt, "cruise_altitude_ft", errors) ?? _state.CruiseAltitudeFt,
                Runway = RunwayId(update.Runway, errors) ?? _state.Runway,
                Gate = update.Gate ?? _state.Gate,
                Squawk = SquawkCode(update.Squawk, errors) ?? _state.Squawk,
                Route = update.Route ?? _state.Route,
                LastClearance = update.Clearance ?? _state.LastClearance,
            };

            var airport = RelevantAirport(next, telemetry!);
            if (update.Runway is not null && errors.Count == 0 && airport is { Runways.Count: > 0 } && airport.FindRunway(next.Runway) is null)
                errors.Add($"{airport.Icao} has no runway {next.Runway}. It has {string.Join(", ", airport.Runways.Select(r => r.Name))}.");

            next = ApplyController(next, update, gate, airport, errors);
            if (errors.Count > 0) return new(false, _state, errors, []);

            if (update.Phase is { } phase && PhaseConflict(phase, telemetry!) is { } conflict) warnings.Add(conflict);

            _state = next;
            logger.LogInformation("ATC state: {Phase}, {Controller} on {Frequency}", next.Phase,
                next.Controller?.Name, next.Controller is { } c ? RadioFrequency.Format(c.Khz) : "-");
            return new(true, next, [], warnings);
        }
    }

    private GateResult Check(AircraftTelemetry? telemetry) =>
        FrequencyGate.Evaluate(telemetry, _state, options.FrequencyToleranceKhz);

    private static string? RejectByGate(AtcUpdate update, GateResult gate) => gate.Status switch
    {
        RadioStatus.OK => null,
        // The old controller can still correct or repeat the handoff, but has no authority over anything else.
        RadioStatus.WRONG_PREVIOUS when update.IsHandoffOnly => null,
        RadioStatus.WRONG_PREVIOUS => "The pilot is on the previous controller's frequency. That controller may only repeat or correct the handoff.",
        RadioStatus.NO_RESPONSE => "The pilot is not on a controller's frequency, so nothing was said and nothing changes.",
        _ => "No flight is available from the simulator.",
    };

    private AtcState ApplyController(AtcState next, AtcUpdate update, GateResult gate, AirportLayout? airport, List<string> errors)
    {
        if (gate.InitialContact)
        {
            if (update.Controller is null)
            {
                errors.Add("First contact: set 'controller' to the station the pilot called, e.g. \"Warsaw Delivery\".");
                return next;
            }
            next = next with { Controller = new(update.Controller, gate.Radio!.ActiveKhz) };
        }
        else if (update.Controller is not null && update.Controller != next.Controller!.Name)
        {
            errors.Add($"The active controller is {next.Controller.Name}. Use 'handoff_controller' and 'handoff_frequency' to change it.");
            return next;
        }

        if (!update.IsHandoff) return next;

        if (update.HandoffController is null || update.HandoffFrequencyMhz is null)
        {
            errors.Add("A handoff needs both 'handoff_controller' and 'handoff_frequency'.");
            return next;
        }
        if (!RadioFrequency.TryParseChannel(update.HandoffFrequencyMhz.Value, out var khz))
        {
            errors.Add($"{update.HandoffFrequencyMhz} MHz is not a COM channel a pilot can dial (118.000-136.990, 25 or 8.33 kHz spacing).");
            return next;
        }

        if (FrequencyAdvisor.CheckHandoff(update.HandoffController, khz, airport,
            new[] { next.Origin, next.Destination }.Select(airports.Cached).OfType<AirportLayout>(), options.FrequencyToleranceKhz) is { } wrong)
        {
            errors.Add(wrong);
            return next;
        }

        // Correcting a handoff keeps the controller the pilot is still tuned to as the previous one.
        var from = gate.Status == RadioStatus.WRONG_PREVIOUS ? next.PreviousController : next.Controller;
        return next with { PreviousController = from, Controller = new(update.HandoffController, khz) };
    }

    private static string? PhaseConflict(FlightPhase phase, AircraftTelemetry telemetry) => phase switch
    {
        <= FlightPhase.HOLD_SHORT or >= FlightPhase.LANDED_TAXI_IN when !telemetry.OnGround =>
            $"Phase {phase} was set but the aircraft is airborne.",
        >= FlightPhase.ENROUTE and <= FlightPhase.APPROACH when telemetry.OnGround =>
            $"Phase {phase} was set but the aircraft is on the ground.",
        _ => null,
    };

    private static string? Airport(string? value, string field, List<string> errors)
    {
        if (value is null) return null;
        if (Region.IsIcaoCode(value)) return value.ToUpperInvariant();
        errors.Add($"'{field}' must be a four-character ICAO airport code, got \"{value}\".");
        return null;
    }

    private static int? Altitude(int? value, string field, List<string> errors)
    {
        if (value is null or (>= 500 and <= 60_000)) return value;
        errors.Add($"'{field}' must be in feet (FL350 is 35000), got {value}.");
        return null;
    }

    private static string? RunwayId(string? value, List<string> errors)
    {
        if (value is null) return null;
        if (AirportLayout.NormalizeRunway(value) is { } runway) return runway;
        errors.Add($"'runway' must look like 05L or 27, got \"{value}\".");
        return null;
    }

    private static string? SquawkCode(string? value, List<string> errors)
    {
        if (value is null || SquawkPattern().IsMatch(value)) return value;
        errors.Add($"'squawk' must be four digits from 0 to 7, got \"{value}\".");
        return null;
    }

    /// <summary>Models often send "" or 0 for a field they mean to leave out.</summary>
    private static AtcUpdate BlankToNull(AtcUpdate u) => u with
    {
        Controller = Clean(u.Controller),
        HandoffController = Clean(u.HandoffController),
        Callsign = Clean(u.Callsign),
        AircraftType = Clean(u.AircraftType),
        Origin = Clean(u.Origin),
        Destination = Clean(u.Destination),
        Runway = Clean(u.Runway),
        Gate = Clean(u.Gate),
        Squawk = Clean(u.Squawk),
        Route = Clean(u.Route),
        Clearance = Clean(u.Clearance),
        ClearedAltitudeFt = u.ClearedAltitudeFt is 0 ? null : u.ClearedAltitudeFt,
        CruiseAltitudeFt = u.CruiseAltitudeFt is 0 ? null : u.CruiseAltitudeFt,
        HandoffFrequencyMhz = u.HandoffFrequencyMhz is 0 ? null : u.HandoffFrequencyMhz,
    };

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex("^[0-7]{4}$")]
    private static partial Regex SquawkPattern();
}
