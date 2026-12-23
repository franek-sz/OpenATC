using System.ComponentModel;
using ModelContextProtocol.Server;
using OpenATC.Server.Navigation;
using OpenATC.Server.Services;
using OpenATC.Server.SimConnect;
using OpenATC.Server.Voice;

namespace OpenATC.Server.Tools;

[McpServerToolType]
public sealed class AtcTools(
    AtcStateMachine atc, ISimConnectClient sim, AirportDirectory airports, EnrouteCenters centers, WeatherClient weather,
    OpenAtcOptions options, TimeProvider time, HandedOverReplies? replies = null)
{
    /// <summary>Aircraft are known up to 50 NM from the pilot, so within this distance the whole final is in view.</summary>
    private const double RunwayInViewNm = 40;
    private const double TrafficOfInterestNm = 25;

    [McpServerTool(Name = "get_atc_context", ReadOnly = true)]
    [Description("Call this before answering EVERY pilot message. Checks the frequency dialed in the cockpit and says who may reply (radio_status), then returns the aircraft, weather, phraseology region, current ATC state, the airport's frequencies and runways, traffic on the assigned runway and the closest traffic.")]
    public async Task<string> GetAtcContext(CancellationToken cancellationToken)
    {
        replies?.PilotCalled();
        var (state, gate, telemetry, plan) = atc.Snapshot();
        var nearest = telemetry is null ? null : airports.Nearest(telemetry);
        if (gate.Status == RadioStatus.OK) await airports.GetAsync(Region.RelevantAirport(state, nearest), cancellationToken);
        return ToolJson.Serialize(gate.Status switch
        {
            RadioStatus.SIM_DISCONNECTED => new
            {
                RadioStatus = gate.Status,
                sim.Status.Detail,
                Instruction = "Do not act as ATC. Tell the pilot in one plain line that ATC is unavailable, giving the reason in 'detail'.",
            },
            RadioStatus.NO_RESPONSE => NoResponse(gate),
            RadioStatus.WRONG_PREVIOUS => WrongPrevious(state, gate, nearest),
            _ => Full(state, gate, telemetry!, plan, nearest),
        });
    }

    [McpServerTool(Name = "update_atc_state")]
    [Description("Record what you are about to tell the pilot: clearances, assignments, phase changes and frequency handoffs. Call it once, BEFORE replying, with only the fields that changed. If applied is false, nothing was recorded: fix the errors and call again, or do not issue the instruction.")]
    public string UpdateAtcState(
        [Description("Flight phase after this instruction.")] FlightPhase? phase = null,
        [Description("Only on first contact: the station the pilot called, e.g. \"Warsaw Delivery\". It is bound to the frequency the pilot is tuned to.")] string? controller = null,
        [Description("Next controller when handing off, e.g. \"Warsaw Tower\". Requires handoff_frequency.")] string? handoff_controller = null,
        [Description("Next controller's frequency in MHz, e.g. 118.305. Requires handoff_controller.")] double? handoff_frequency = null,
        [Description("Callsign as spoken, e.g. \"LOT 123\".")] string? callsign = null,
        [Description("ICAO aircraft type, e.g. A20N, A388.")] string? aircraft_type = null,
        [Description("Departure airport ICAO code.")] string? origin = null,
        [Description("Destination airport ICAO code.")] string? destination = null,
        [Description("Cleared altitude in feet. FL350 is 35000.")] int? cleared_altitude_ft = null,
        [Description("Planned cruise level in feet, if the pilot gives one.")] int? cruise_altitude_ft = null,
        [Description("Assigned runway, e.g. 05L.")] string? runway = null,
        [Description("Assigned gate or stand.")] string? gate = null,
        [Description("Assigned transponder code, four digits 0-7.")] string? squawk = null,
        [Description("Cleared route: SID and airway route, or taxi route.")] string? route = null,
        [Description("One-line summary of the clearance being issued. Does not replace the other fields: also set runway, cleared_altitude_ft, squawk and route.")] string? clearance = null,
        [Description("Your radio transmission, word for word as you are about to write it. It is played in the pilot's headset once the update is applied, so do not call speak_transmission as well.")] string? say = null)
    {
        var result = atc.Apply(new AtcUpdate
        {
            Phase = phase,
            Controller = controller,
            HandoffController = handoff_controller,
            HandoffFrequencyMhz = handoff_frequency,
            Callsign = callsign,
            AircraftType = aircraft_type,
            Origin = origin,
            Destination = destination,
            ClearedAltitudeFt = cleared_altitude_ft,
            CruiseAltitudeFt = cruise_altitude_ft,
            Runway = runway,
            Gate = gate,
            Squawk = squawk,
            Route = route,
            Clearance = clearance,
        });

        // Spoken after the update, which names the controller on first contact, and never if it was refused.
        bool? played = result.Applied && !string.IsNullOrWhiteSpace(say) ? replies?.Speak(say) : null;

        return ToolJson.Serialize(result.Applied
            ? new { result.Applied, Played = played, Warnings = result.Warnings.Count > 0 ? result.Warnings : null, AtcState = Describe(result.State) }
            : new { result.Applied, result.Errors });
    }

    [McpServerTool(Name = "start_new_flight", Destructive = true)]
    [Description("Erase all ATC state. Call ONLY when the pilot explicitly asks to start a new flight or reset, never to work around a radio_status.")]
    public string StartNewFlight()
    {
        atc.Reset();
        return ToolJson.Serialize(new { Applied = true, Instruction = "Confirm in one plain line that ATC was reset for a new flight." });
    }

    private static object NoResponse(GateResult gate) => new
    {
        RadioStatus = gate.Status,
        Radio = gate.RadioName,
        TunedFrequency = RadioFrequency.Format(gate.Radio!.ActiveKhz),
        Instruction = $"Nobody hears this call. Reply with exactly this line and nothing else: [static - no response on {RadioFrequency.Format(gate.Radio.ActiveKhz)}]",
    };

    private object WrongPrevious(AtcState state, GateResult gate, string? nearest) => new
    {
        RadioStatus = gate.Status,
        Radio = gate.RadioName,
        TunedFrequency = RadioFrequency.Format(gate.Radio!.ActiveKhz),
        YouAre = state.PreviousController!.Name,
        state.Callsign,
        AssignedController = state.Controller!.Name,
        AssignedFrequency = RadioFrequency.Format(state.Controller.Khz),
        Phraseology = Phraseology(state, nearest).Style,
        Instruction = "You already handed this pilot off. If this is a correct readback of the handoff, reply with a brief goodbye or nothing more than the callsign. Otherwise tell them in one short line to contact assigned_controller on assigned_frequency. Issue no clearances and answer no other request.",
    };

    private object Full(AtcState state, GateResult gate, AircraftTelemetry t, FlightPlan? plan, string? nearest)
    {
        var region = Phraseology(state, nearest);
        var airport = airports.Cached(region.Airport);
        var type = state.AircraftType ?? TrafficAircraft.TypeFromModel(t.Model);
        var center = centers.Nearest(t.Latitude, t.Longitude);
        return new
        {
            RadioStatus = gate.Status,
            Radio = gate.RadioName,
            TunedFrequency = RadioFrequency.Format(gate.Radio!.ActiveKhz),
            YouAre = state.Controller?.Name,
            FirstContact = gate.InitialContact ? new
            {
                TunedStationIdent = NullIfEmpty(gate.Radio.StationIdent),
                TunedStationType = NullIfEmpty(gate.Radio.StationType),
                Instruction = "No controller is assigned yet. Before replying, call update_atc_state with 'controller' set to the station the pilot called.",
            } : null,
            Phraseology = region,
            AtcState = Describe(state),
            FlightPlan = plan is null ? null : new { plan.Sid, plan.Star, plan.Route, plan.OriginRunway, plan.DestinationRunway },
            // The real frequencies, so a handoff never has to be guessed.
            Frequencies = airport is null ? null : new
            {
                Airport = airport.Icao,
                Delivery = List(airport, ControllerRole.Delivery),
                Ground = List(airport, ControllerRole.Ground),
                Tower = List(airport, ControllerRole.Tower),
                Departure = List(airport, ControllerRole.Departure),
                Approach = List(airport, ControllerRole.Approach),
            },
            // What most replies need, so that it does not cost another round trip to look it up.
            Runways = airport?.Runways.SelectMany(r => r.Ends)
                .Select(e => $"{e.Name}: heading {airport.HeadingMagnetic(e):000}, {e.LengthM:0} m"),
            ActiveRunwayStatus = airport is null ? null : ActiveRunway(state, airport, t),
            ClosestTraffic = TrafficPicture.Closest(sim.Traffic, t, TrafficOfInterestNm) is { } traffic ? TrafficPicture.Describe(traffic)
                : $"no {(t.OnGround ? "moving" : "airborne")} traffic within {TrafficOfInterestNm:0} NM",
            Metar = weather.Cached(region.Airport)?.Raw,
            NearestCenter = center is null ? null : $"{center.Name} {center.Frequency:0.000}",
            Aircraft = new
            {
                t.Title,
                Type = type,
                WakeCategory = WakeCategory.Of(type),
                Registration = NullIfEmpty(t.AtcId),
                Airline = NullIfEmpty(t.AtcAirline),
                FlightNumber = NullIfEmpty(t.AtcFlightNumber),
                Latitude = Math.Round(t.Latitude, 5),
                Longitude = Math.Round(t.Longitude, 5),
                IndicatedAltitudeFt = Whole(t.IndicatedAltitudeFt),
                AltitudeAglFt = Whole(t.AltitudeAglFt),
                IndicatedAirspeedKt = Whole(t.IndicatedAirspeedKt),
                GroundSpeedKt = Whole(t.GroundSpeedKt),
                VerticalSpeedFpm = Whole(t.VerticalSpeedFpm),
                HeadingMagnetic = Whole(t.HeadingMagneticDeg),
                t.OnGround,
                CurrentStand = t.OnGround && airport is not null ? GateAllocator.StandAt(airport, airport.ToLocal(t.Latitude, t.Longitude))?.Name : null,
                t.Squawk,
                Transponder = t.TransponderState switch
                {
                    0 => "OFF", 1 => "STANDBY", 2 => "TEST", 3 => "ON", 4 => "ALT", 5 => "GROUND", _ => "UNKNOWN",
                },
                SquawkMatchesAssigned = state.Squawk is null ? (bool?)null : state.Squawk == t.Squawk,
                DataAgeSeconds = Whole((time.GetUtcNow() - t.ReceivedAt).TotalSeconds),
            },
            WeatherAtAircraft = new
            {
                WindDirectionMagnetic = MagneticWind(t),
                WindSpeedKt = Whole(t.WindSpeedKt),
                QnhHpa = Math.Floor(t.SeaLevelPressureHpa),
                AltimeterInhg = Math.Round(t.SeaLevelPressureHpa * 0.0295299830714, 2),
                TemperatureC = Whole(t.TemperatureC),
            },
        };
    }

    private object? ActiveRunway(AtcState state, AirportLayout airport, AircraftTelemetry t)
    {
        if (airport.FindRunway(state.Runway) is not { } runway
            || Geo.DistanceNm(t.Latitude, t.Longitude, airport.Latitude, airport.Longitude) > RunwayInViewNm) return null;
        var check = RunwayChecker.Check(airport, runway, sim.Traffic);
        return new { check.Runway, check.Advice, Traffic = EventWatcher.Describe(check) };
    }

    private static string[]? List(AirportLayout airport, ControllerRole role) =>
        FrequencyAdvisor.For(airport, role).Take(5).Select(f => RadioFrequency.Format(f.Khz)).ToArray() is { Length: > 0 } known ? known : null;

    private RegionInfo Phraseology(AtcState state, string? nearest)
    {
        var airport = Region.RelevantAirport(state, nearest);
        var style = airport is null ? options.DefaultRegion : Region.FromAirport(airport);
        return new(style, airport,
            style == PhraseologyStyle.ICAO ? "hPa" : "inHg",
            style != PhraseologyStyle.ICAO ? "18000 ft / FL180"
                : airports.Cached(airport)?.TransitionAltitudeFt is { } feet ? $"transition altitude {feet} ft" : "local transition altitude",
            style == PhraseologyStyle.FAA ? "phraseology-faa.md" : "phraseology-icao.md");
    }

    private sealed record RegionInfo(PhraseologyStyle Style, string? Airport, string PressureUnit, string Transition, string Rules);

    private static object Describe(AtcState s) => new
    {
        s.Phase,
        s.Callsign,
        s.AircraftType,
        s.Origin,
        s.Destination,
        ActiveController = s.Controller?.Name,
        ActiveFrequency = s.Controller is { } c ? RadioFrequency.Format(c.Khz) : null,
        PreviousController = s.PreviousController?.Name,
        s.ClearedAltitudeFt,
        s.CruiseAltitudeFt,
        s.Runway,
        s.Gate,
        s.Squawk,
        s.Route,
        s.LastClearance,
    };

    /// <summary>Tower winds are magnetic and rounded to ten degrees; north is 360, never 0.</summary>
    private static int MagneticWind(AircraftTelemetry t)
    {
        var degrees = ((int)Math.Round((t.WindDirectionTrueDeg - t.MagneticVariationDeg) / 10) * 10 % 360 + 360) % 360;
        return degrees == 0 ? 360 : degrees;
    }

    private static int Whole(double value) => (int)Math.Round(value);
    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;
}
