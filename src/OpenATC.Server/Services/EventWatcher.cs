using OpenATC.Server.Navigation;
using OpenATC.Server.SimConnect;

namespace OpenATC.Server.Services;

/// <param name="Key">Identifies the situation; the same key is not raised again until its cooldown ends.</param>
/// <param name="Label">Short text shown in the chat instead of the full event.</param>
public sealed record AtcEvent(string Key, string Label, string Facts, string Action)
{
    public string Text => $"[ATC_EVENT] {Label}\nFacts: {Facts}\nAction: {Action}";
}

public sealed record WatcherInput(
    AtcSnapshot Atc,
    AirportLayout? Departure,
    AirportLayout? Destination,
    IReadOnlyList<TrafficAircraft> Traffic,
    DateTimeOffset Now);

/// <summary>
/// Notices the moments when a controller would speak first. It only decides that something should be said;
/// the model decides how. Nothing is raised while the pilot could not hear it.
/// </summary>
public sealed class EventWatcher(EnrouteCenters centers, OpenAtcOptions options)
{
    private static readonly TimeSpan BetweenEvents = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan BeforeRepeat = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan BetweenTrafficCalls = TimeSpan.FromSeconds(60);
    private const int MaxRepeats = 2;

    private readonly Dictionary<string, (int Count, DateTimeOffset Last)> _raised = [];
    private DateTimeOffset _lastEvent = DateTimeOffset.MinValue;
    private ControllerStation? _controller;
    private DateTimeOffset _controllerSince;

    public AtcEvent? Evaluate(WatcherInput input)
    {
        var (state, gate, telemetry, _) = input.Atc;
        if (state.Controller != _controller)
        {
            if (state.Controller is null) _raised.Clear();
            _controller = state.Controller;
            _controllerSince = input.Now;
        }
        if (telemetry is null || state.Controller is null || input.Now - _lastEvent < BetweenEvents) return null;

        var next = gate.Status switch
        {
            RadioStatus.OK => Candidates(input, telemetry).FirstOrDefault(e => MayRaise(e.Key, input.Now)),
            RadioStatus.WRONG_PREVIOUS => MissedHandoff(state, input.Now),
            _ => null,
        };
        if (next is null) return null;

        _raised[next.Key] = (_raised.GetValueOrDefault(next.Key).Count + 1, input.Now);
        _lastEvent = input.Now;
        return next;
    }

    private bool MayRaise(string key, DateTimeOffset now)
    {
        if (!_raised.TryGetValue(key, out var past)) return true;
        return key.StartsWith("traffic:", StringComparison.Ordinal)
            ? now - past.Last >= BetweenTrafficCalls
            : past.Count < MaxRepeats && now - past.Last >= BeforeRepeat;
    }

    private AtcEvent? MissedHandoff(AtcState state, DateTimeOffset now)
    {
        var key = $"missed:{state.Controller}";
        var due = options.MissedHandoffReminderSeconds > 0
            && now - _controllerSince >= TimeSpan.FromSeconds(options.MissedHandoffReminderSeconds)
            && !_raised.ContainsKey(key);
        return !due ? null : new(key, "Missed handoff",
            $"The pilot is still on {state.PreviousController!.Name}'s frequency.",
            $"As {state.PreviousController.Name}, tell the pilot once to contact {state.Controller!.Name} on {RadioFrequency.Format(state.Controller.Khz)}.");
    }

    private IEnumerable<AtcEvent> Candidates(WatcherInput input, AircraftTelemetry t) =>
        t.OnGround ? OnGround(input, t) : Airborne(input, t);

    private static IEnumerable<AtcEvent> OnGround(WatcherInput input, AircraftTelemetry t)
    {
        var state = input.Atc.State;
        var role = state.Controller!.Role;

        if (state.Phase is >= FlightPhase.DEPARTURE and <= FlightPhase.FINAL)
        {
            if (role == ControllerRole.Tower && t.GroundSpeedKt < 30 && input.Destination is { } arrival
                && RunwayChecker.RunwayUnder(arrival, t.Latitude, t.Longitude) is null)
                yield return new("vacated", "Runway vacated",
                    $"The aircraft landed at {arrival.Icao} and has left the runway. {Frequencies(arrival, ControllerRole.Ground)}",
                    "Hand off to Ground and set phase LANDED_TAXI_IN. Ground assigns the stand and taxi route when the pilot calls.");
            yield break;
        }

        if (state.Phase > FlightPhase.TAKEOFF || t.GroundSpeedKt >= 3 || input.Departure is not { } airport
            || airport.FindRunway(state.Runway) is not { } runway) yield break;

        var position = airport.ToLocal(t.Latitude, t.Longitude);
        var clearedToGo = Said(state, "take-off", "takeoff", "take off");
        if (runway.Contains(position))
        {
            if (role == ControllerRole.Tower && !clearedToGo && Said(state, "line up"))
            {
                var check = RunwayChecker.Check(airport, runway, input.Traffic);
                if (check.Advice != RunwayAdvice.HOLD_SHORT)
                    yield return new($"lineup:{runway.Name}", "Ready on the runway",
                        $"The aircraft is lined up and waiting on runway {runway.Name}. {Describe(check)}",
                        "Issue the take-off clearance and set phase TAKEOFF.");
            }
            yield break;
        }

        var atHoldingPoint = airport.TaxiPoints.Any(p => p.HoldShort
            && p.Position.DistanceTo(position) < 80 && Math.Abs(runway.Across(p.Position)) < 200);
        if (!atHoldingPoint) yield break;

        if (role == ControllerRole.Ground)
            yield return new($"hold-ground:{runway.Name}", "Holding short",
                $"The aircraft has stopped at the holding point for runway {runway.Name}. {Frequencies(airport, ControllerRole.Tower)}",
                "Hand off to Tower and set phase HOLD_SHORT.");
        else if (role == ControllerRole.Tower && !clearedToGo && !Said(state, "line up"))
        {
            var check = RunwayChecker.Check(airport, runway, input.Traffic);
            yield return new($"hold-tower:{runway.Name}:{check.Advice}", "Holding short",
                $"The aircraft is holding short of runway {runway.Name}. {Describe(check)}",
                check.Advice == RunwayAdvice.HOLD_SHORT
                    ? "Tell the pilot to hold short and name the traffic. Set phase HOLD_SHORT."
                    : "Issue a line-up or take-off clearance for this runway.");
        }
    }

    private IEnumerable<AtcEvent> Airborne(WatcherInput input, AircraftTelemetry t)
    {
        var state = input.Atc.State;
        var plan = input.Atc.Plan;
        var role = state.Controller!.Role;
        var altitude = t.IndicatedAltitudeFt;
        var cruise = state.CruiseAltitudeFt;
        var outbound = state.Phase <= FlightPhase.ENROUTE;
        var atRadar = role is ControllerRole.Departure or ControllerRole.Approach or ControllerRole.Center;
        double? toDestination = input.Destination is { } d
            ? Geo.DistanceNm(t.Latitude, t.Longitude, d.Latitude, d.Longitude) : null;

        if (t.AltitudeAglFt > 1000 && ClosestConflict(input.Traffic, t) is { } conflict)
            yield return new($"traffic:{conflict.Aircraft.ObjectId}", "Traffic", TrafficPicture.Describe(conflict),
                "Give the pilot a traffic advisory.");

        if (outbound)
        {
            if (t.AltitudeAglFt > 1200 && t.VerticalSpeedFpm > 300 && state.Phase <= FlightPhase.DEPARTURE
                && role is ControllerRole.Tower or ControllerRole.Ground or ControllerRole.Delivery)
                yield return new("airborne", "Airborne",
                    $"The aircraft is climbing through {altitude:0} ft. {(input.Departure is { } from ? Frequencies(from, ControllerRole.Departure) : "")}",
                    "Hand off to Departure and set phase DEPARTURE.");

            // Checked before climbs: a level flight near its descent point needs a descent, not another climb.
            if (role == ControllerRole.Center && Math.Abs(t.VerticalSpeedFpm) < 500 && altitude > 10_000
                && IsNearTopOfDescent(t, plan, input.Destination, toDestination))
                yield return new("tod", "Top of descent",
                    $"{toDestination:0} NM to {state.Destination}, level at {altitude:0} ft."
                    + (plan?.Star is { } star ? $" Planned arrival {star}." : "")
                    + (plan?.DestinationRunway is { } rwy ? $" Planned runway {rwy}." : ""),
                    "Issue a descent clearance with the arrival and expected runway. Set phase DESCENT.");

            if (role is ControllerRole.Departure or ControllerRole.Approach && altitude > 12_000 && t.VerticalSpeedFpm > -300
                && centers.Nearest(t.Latitude, t.Longitude) is { } first)
                yield return new("to-center", "Leaving departure airspace",
                    $"The aircraft is climbing through {altitude:0} ft. Next: {first.Name} on {first.Frequency:0.000}.",
                    "Hand off to that center and set phase ENROUTE.");

            if (atRadar && cruise is not null && state.ClearedAltitudeFt < cruise && altitude > state.ClearedAltitudeFt - 1500
                && t.VerticalSpeedFpm > -300)
                yield return new($"climb:{state.ClearedAltitudeFt}", "Approaching cleared level",
                    $"Passing {altitude:0} ft, cleared {state.ClearedAltitudeFt} ft, cruise {cruise} ft.",
                    role == ControllerRole.Center
                        ? "Clear the aircraft to climb to its cruise level."
                        : $"Clear a further climb, at most {Math.Min(cruise.Value, 24_000)} ft.");
        }

        if (role == ControllerRole.Center && altitude > 15_000 && centers.Next(state.Controller.Name, t.Latitude, t.Longitude) is { } next)
            yield return new($"center:{next.Name}", "Center boundary",
                $"The aircraft is entering {next.Name}'s airspace, frequency {next.Frequency:0.000}.", "Hand off to that center.");

        if (outbound || input.Destination is not { } airport || toDestination is not { } distance) yield break;

        if (role == ControllerRole.Center && distance <= 40)
            yield return new("to-approach", "Entering approach airspace",
                $"{distance:0} NM from {airport.Icao}, {altitude:0} ft. {Frequencies(airport, ControllerRole.Approach)}",
                "Hand off to Approach and set phase APPROACH.");

        if (role == ControllerRole.Approach && distance <= 12)
            yield return new("to-tower", "Final approach",
                $"{distance:0} NM from {airport.Icao}, {altitude:0} ft. {Frequencies(airport, ControllerRole.Tower)}",
                "If the aircraft has its approach clearance, hand off to Tower and set phase FINAL. If not, clear it for the approach first.");
        else if (role == ControllerRole.Approach && distance <= 25 && !Said(state, "approach"))
            yield return new("approach-clearance", "Approach clearance due",
                $"{distance:0} NM from {airport.Icao}, {altitude:0} ft, runway {state.Runway ?? "not assigned"}.",
                "Clear the aircraft for the approach to its landing runway.");
        else if (role is ControllerRole.Approach or ControllerRole.Center && state.ClearedAltitudeFt is { } cleared
            && Math.Abs(altitude - cleared) < 1000 && cleared > airport.ElevationFt + 4000)
            yield return new($"descend:{cleared}", "Approaching cleared level",
                $"Passing {altitude:0} ft, cleared {cleared} ft, {distance:0} NM from {airport.Icao} (elevation {airport.ElevationFt:0} ft).",
                "Clear a further descent suited to the distance, about 3 NM per 1000 ft.");

        if (role == ControllerRole.Tower && distance <= 6 && !Said(state, "land") && airport.FindRunway(state.Runway) is { } landing)
        {
            var check = RunwayChecker.Check(airport, landing, input.Traffic);
            yield return new($"landing:{check.OnRunway.Count > 0}", "Short final",
                $"{distance:0.0} NM from {airport.Icao}, runway {landing.Name}. {Describe(check)}",
                check.OnRunway.Count > 0 ? "Tell the pilot to continue and why." : "Issue the landing clearance.");
        }
    }

    private static bool IsNearTopOfDescent(AircraftTelemetry t, FlightPlan? plan, AirportLayout? destination, double? toDestination)
    {
        if (plan?.TopOfDescent is { } tod && Geo.DistanceNm(t.Latitude, t.Longitude, tod.Latitude, tod.Longitude) <= 20) return true;
        if (destination is null) return false;
        // Without a plan, or well off it: three miles per thousand feet, plus some room to react.
        var margin = plan?.TopOfDescent is null ? 20 : 5;
        return toDestination <= (t.IndicatedAltitudeFt - destination.ElevationFt) / 1000 * 3 + margin;
    }

    private static TrafficTarget? ClosestConflict(IReadOnlyList<TrafficAircraft> traffic, AircraftTelemetry t) =>
        traffic.Where(a => !a.OnGround).Select(a => TrafficPicture.Relate(a, t))
            .Where(x => x.DistanceNm < 3 && Math.Abs(x.RelativeAltitudeFt) < 1000)
            .MinBy(x => x.DistanceNm);

    private static bool Said(AtcState state, params string[] words) =>
        state.LastClearance is { } text && words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static string Frequencies(AirportLayout airport, ControllerRole role)
    {
        var known = FrequencyAdvisor.For(airport, role).Take(2).ToList();
        return known.Count == 0 ? "" : $"{role} at {airport.Icao}: {string.Join(" or ", known.Select(f => RadioFrequency.Format(f.Khz)))}.";
    }

    public static string Describe(RunwayStatus check)
    {
        var parts = new List<string>();
        if (check.OnRunway.Count > 0) parts.Add($"On the runway: {string.Join(", ", check.OnRunway.Select(a => a.Label))}.");
        foreach (var f in check.OnFinal) parts.Add($"{f.Aircraft.Label} on {f.DistanceNm:0.0} NM final runway {f.Runway}.");
        foreach (var f in check.OnFinalForCrossingRunway) parts.Add($"{f.Aircraft.Label} on {f.DistanceNm:0.0} NM final for crossing runway {f.Runway}.");
        return parts.Count == 0 ? "No conflicting traffic." : string.Join(" ", parts);
    }
}
