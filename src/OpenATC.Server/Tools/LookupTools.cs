using System.ComponentModel;
using ModelContextProtocol.Server;
using OpenATC.Server.Navigation;
using OpenATC.Server.Services;
using OpenATC.Server.SimConnect;

namespace OpenATC.Server.Tools;

/// <summary>What a controller looks up while talking. All but the flight plan stay silent when the pilot is not being heard.</summary>
[McpServerToolType]
public sealed class LookupTools(
    AtcStateMachine atc, ISimConnectClient sim, AirportDirectory airports, WeatherClient weather, SimBriefClient simBrief, OpenAtcOptions options)
{
    private const string NotHeard = "The pilot is not on an active controller's frequency. Call get_atc_context and follow its instruction.";

    [McpServerTool(Name = "load_simbrief_plan")]
    [Description("Load the pilot's latest SimBrief flight plan: callsign, aircraft, route, SID, STAR, cruise level and runways. Call when the pilot asks to load or refresh it.")]
    public async Task<string> LoadSimBriefPlan(
        [Description("SimBrief username. Leave out to use the configured one.")] string? username = null,
        CancellationToken cancellationToken = default)
    {
        var name = string.IsNullOrWhiteSpace(username) ? options.SimBriefUsername : username.Trim();
        if (string.IsNullOrWhiteSpace(name))
            return ToolJson.Error("No SimBrief username is set. Ask the pilot for it, or have them set SimBriefUsername in config/openatc.json.");

        var (plan, error) = await simBrief.FetchAsync(name, cancellationToken);
        if (plan is null) return ToolJson.Error(error!);
        atc.LoadPlan(plan);
        return ToolJson.Serialize(new
        {
            Loaded = true, plan.Callsign, plan.AircraftType, plan.Origin, plan.OriginRunway, plan.Destination, plan.DestinationRunway,
            plan.Sid, plan.Star, plan.Route, plan.CruiseAltitudeFt, HasTopOfDescent = plan.TopOfDescent is not null,
            Instruction = "Confirm in one plain line that the plan is loaded. This is not a radio call.",
        });
    }

    [McpServerTool(Name = "get_airport_info", ReadOnly = true)]
    [Description("Runways, frequencies, elevation and transition altitude of an airport, read from the simulator. get_atc_context already gives the frequencies and runways of the airport in use.")]
    public async Task<string> GetAirportInfo(
        [Description("ICAO code. Leave out for the airport in use.")] string? icao = null, CancellationToken cancellationToken = default)
    {
        if (await OpenAsync(icao, cancellationToken) is not ({ } airport, _, _)) return Unavailable(icao);
        return ToolJson.Serialize(new
        {
            airport.Icao,
            airport.Name,
            ElevationFt = (int)Math.Round(airport.ElevationFt),
            airport.TransitionAltitudeFt,
            Phraseology = Region.FromAirport(airport.Icao),
            Runways = airport.Runways.SelectMany(r => r.Ends).Select(e => new
            {
                e.Name,
                HeadingMagnetic = airport.HeadingMagnetic(e),
                LengthM = (int)Math.Round(e.LengthM),
            }),
            Frequencies = airport.Frequencies.Select(f => $"{f.Type} {f.Name} {RadioFrequency.Format(f.Khz)}"),
        });
    }

    [McpServerTool(Name = "get_weather", ReadOnly = true, OpenWorld = true)]
    [Description("Real-world METAR for an airport, compared with the weather at the aircraft in the simulator.")]
    public async Task<string> GetWeather(
        [Description("ICAO code. Leave out for the airport in use.")] string? icao = null, CancellationToken cancellationToken = default)
    {
        var (state, gate, telemetry, _) = atc.Snapshot();
        if (gate.Status != RadioStatus.OK) return ToolJson.Error(NotHeard);
        var code = icao?.Trim().ToUpperInvariant() ?? Region.RelevantAirport(state, airports.Nearest(telemetry!));
        if (!Region.IsIcaoCode(code)) return ToolJson.Error("Give a four-character ICAO airport code.");

        var metar = await weather.GetMetarAsync(code!, cancellationToken);
        var simQnh = telemetry!.SeaLevelPressureHpa;
        var differs = metar?.QnhHpa is { } real && Math.Abs(real - simQnh) > 2;
        return ToolJson.Serialize(new
        {
            Airport = code,
            Metar = metar?.Raw ?? "not available",
            QnhAtAircraftHpa = Math.Floor(simQnh),
            Note = differs ? "The simulator's pressure differs from the METAR. Give the pilot the simulator's value near this airport." : null,
        });
    }

    [McpServerTool(Name = "get_nearby_traffic", ReadOnly = true)]
    [Description("Other aircraft around the pilot, nearest first, with clock position, distance and relative altitude. The closest one is already in get_atc_context as closest_traffic.")]
    public string GetNearbyTraffic(
        [Description("Radius in nautical miles, up to 50.")] double radius_nm = 25,
        [Description("Also list aircraft parked or standing still.")] bool include_stationary = false)
    {
        var (_, gate, telemetry, _) = atc.Snapshot();
        if (gate.Status != RadioStatus.OK) return ToolJson.Error(NotHeard);
        var targets = sim.Traffic
            .Where(t => include_stationary || t.IsMoving)
            .Select(t => TrafficPicture.Relate(t, telemetry!))
            .Where(t => t.DistanceNm <= Math.Clamp(radius_nm, 1, 50))
            .OrderBy(t => t.DistanceNm)
            .ToList();
        return ToolJson.Serialize(new
        {
            Total = targets.Count,
            Traffic = targets.Take(12).Select(t => new
            {
                Description = TrafficPicture.Describe(t),
                t.Aircraft.OnGround,
                AltitudeFt = (int)Math.Round(t.Aircraft.AltitudeFt),
                GroundSpeedKt = (int)Math.Round(t.Aircraft.GroundSpeedKt),
            }),
        });
    }

    [McpServerTool(Name = "check_runway_clear", ReadOnly = true)]
    [Description("Traffic on a runway and on final. Call before a line-up, take-off, landing or runway-crossing clearance and when the pilot asks for a runway, unless active_runway_status in the get_atc_context result for this message already covers that runway.")]
    public async Task<string> CheckRunwayClear(
        [Description("Runway, e.g. 05L.")] string runway,
        [Description("ICAO code. Leave out for the airport in use.")] string? icao = null, CancellationToken cancellationToken = default)
    {
        if (await OpenAsync(icao, cancellationToken) is not ({ } airport, _, _)) return Unavailable(icao);
        if (airport.FindRunway(runway) is not { } end) return NoRunway(airport, runway);
        var check = RunwayChecker.Check(airport, end, sim.Traffic);
        return ToolJson.Serialize(new { Airport = airport.Icao, check.Runway, check.Advice, Traffic = EventWatcher.Describe(check) });
    }

    [McpServerTool(Name = "get_taxi_route", ReadOnly = true)]
    [Description("Taxi route from the aircraft's position to a runway's holding point or to a stand. Give exactly one of runway or gate.")]
    public async Task<string> GetTaxiRoute(
        [Description("Departure runway, e.g. 05L.")] string? runway = null,
        [Description("Stand or gate, e.g. B14.")] string? gate = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(runway) == string.IsNullOrWhiteSpace(gate)) return ToolJson.Error("Give either runway or gate.");
        if (await OpenAsync(null, cancellationToken) is not ({ } airport, { } telemetry, { } position)) return Unavailable(null);
        if (!telemetry.OnGround) return ToolJson.Error("The aircraft is airborne.");

        TaxiRoute route;
        if (!string.IsNullOrWhiteSpace(runway))
        {
            if (airport.FindRunway(runway) is not { } end) return NoRunway(airport, runway);
            route = new TaxiRouter(airport).ToRunway(position, telemetry.HeadingTrueDeg, end);
        }
        else
        {
            var request = GateAllocator.Validate(airport, gate!, RequiredRadius(telemetry), sim.Traffic, position);
            if (request.Option is not { } option) return ToolJson.Error(Explain(request, gate!));
            route = new TaxiRouter(airport).ToStand(position, telemetry.HeadingTrueDeg, option.Stand);
        }

        return ToolJson.Serialize(new
        {
            RoutingStatus = route.Status,
            Via = route.Taxiways.Count > 0 ? string.Join(", ", route.Taxiways) : null,
            CrossesRunways = route.CrossesRunways.Count > 0 ? route.CrossesRunways : null,
            DistanceM = route.Status == RoutingStatus.OK ? (int?)Math.Round(route.DistanceM) : null,
            route.Reason,
            Instruction = route.Status == RoutingStatus.OK
                ? route.CrossesRunways.Count > 0 ? "Name the taxiways in this order. Tell the pilot to hold short of each crossed runway unless check_runway_clear allows the crossing." : "Name the taxiways in this order."
                : "Do not name taxiways. Clear the pilot via preferred route, or to the stand at their discretion.",
        });
    }

    [McpServerTool(Name = "find_available_gates", ReadOnly = true)]
    [Description("Free stands the aircraft fits, best first, or whether one requested stand is free and large enough.")]
    public async Task<string> FindAvailableGates(
        [Description("The stand the pilot asked for, if any.")] string? gate = null,
        [Description("ICAO code. Leave out for the airport in use.")] string? icao = null, CancellationToken cancellationToken = default)
    {
        if (await OpenAsync(icao, cancellationToken) is not ({ } airport, { } telemetry, { } position)) return Unavailable(icao);
        var radius = RequiredRadius(telemetry);
        var request = string.IsNullOrWhiteSpace(gate) ? null : GateAllocator.Validate(airport, gate, radius, sim.Traffic, position);
        var options = request?.Verdict == GateVerdict.AVAILABLE ? [] : GateAllocator.Find(airport, radius, sim.Traffic, position);
        return ToolJson.Serialize(new
        {
            Airport = airport.Icao,
            Requested = request is null ? null : new { Gate = gate, request.Verdict, Reason = request.Option is null ? Explain(request, gate!) : null },
            Available = options.Count > 0 ? options.Take(5).Select(o => new { Gate = o.Stand.Name, o.Stand.Type, RadiusM = Math.Round(o.Stand.RadiusM), o.TightFit }) : null,
            Note = options.Count == 0 && request?.Verdict != GateVerdict.AVAILABLE ? "No free stand fits this aircraft. Offer remote parking at the pilot's discretion." : null,
        });
    }

    private static double RequiredRadius(AircraftTelemetry t) => GateAllocator.RequiredRadius(t.WingspanM > 0 ? t.WingspanM : 36);

    private static string Explain(GateRequest request, string gate) => request.Verdict switch
    {
        GateVerdict.OCCUPIED => $"Stand {gate} is blocked by {request.OccupiedBy!.Label}.",
        GateVerdict.TOO_SMALL => $"Stand {gate} is too small for this aircraft.",
        _ => $"There is no stand {gate} at this airport.",
    };

    private async Task<(AirportLayout? Airport, AircraftTelemetry? Telemetry, LocalPoint? Position)> OpenAsync(string? icao, CancellationToken cancellationToken)
    {
        var (state, gate, telemetry, _) = atc.Snapshot();
        if (gate.Status != RadioStatus.OK) return default;
        var code = string.IsNullOrWhiteSpace(icao) ? Region.RelevantAirport(state, airports.Nearest(telemetry!)) : icao.Trim();
        var airport = await airports.GetAsync(code, cancellationToken);
        return (airport, telemetry, airport?.ToLocal(telemetry!.Latitude, telemetry.Longitude));
    }

    private string Unavailable(string? icao) => ToolJson.Error(atc.Snapshot().Gate.Status != RadioStatus.OK
        ? NotHeard
        : $"The simulator has no data for {(string.IsNullOrWhiteSpace(icao) ? "this airport" : icao)}. If the airport is not known yet, set origin first.");

    private static string NoRunway(AirportLayout airport, string? runway) =>
        ToolJson.Error($"{airport.Icao} has no runway {runway}. It has {string.Join(", ", airport.Runways.Select(r => r.Name))}.");
}
