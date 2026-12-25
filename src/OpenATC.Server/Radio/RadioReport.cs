using OpenATC.Server.Navigation;
using OpenATC.Server.Services;
using OpenATC.Server.SimConnect;
using OpenATC.Server.Speech;
using OpenATC.Server.Voice;

namespace OpenATC.Server.Radio;

/// <summary>What the Web UI shows around the transcript, as of now.</summary>
public sealed class RadioReport(
    AtcStateMachine atc, ISimConnectClient sim, AirportDirectory airports, RadioSession radio, PushToTalk ptt, OpenAtcOptions options,
    RadioVoice? voice = null)
{
    private const double TrafficRadiusNm = 40;
    private const int TrafficRows = 15;

    public object Create()
    {
        var (state, gate, t, plan) = atc.Snapshot();
        var nearest = t is null ? null : airports.Nearest(t);
        var icao = Region.RelevantAirport(state, nearest);
        var airport = airports.Cached(icao);
        var style = icao is null ? options.DefaultRegion : Region.FromAirport(icao);
        var type = state.AircraftType ?? (t is null ? null : TrafficAircraft.TypeFromModel(t.Model));
        return new
        {
            Sim = sim.Status,
            Gate = gate.Status,
            Radios = t is null ? null : new[] { Radio("COM1", t.Com1, gate), Radio("COM2", t.Com2, gate) },
            state.Callsign,
            Controller = state.Controller?.Name,
            ControllerRole = state.Controller?.Role,
            ExpectedFrequency = state.Controller is { } c ? RadioFrequency.Format(c.Khz) : null,
            state.Phase,
            Airport = icao,
            Stand = t is { OnGround: true } && airport is not null ? GateAllocator.StandAt(airport, airport.ToLocal(t.Latitude, t.Longitude))?.Name : null,
            Pressure = t is null ? null : style == PhraseologyStyle.ICAO
                ? $"{Math.Floor(t.SeaLevelPressureHpa):0} hPa" : FormattableString.Invariant($"{t.SeaLevelPressureHpa * 0.0295299830714:0.00} inHg"),
            Squawk = t?.Squawk,
            AssignedSquawk = state.Squawk,
            Transponder = t is null ? null : t.TransponderState switch
            {
                0 => "OFF", 1 => "STBY", 2 => "TEST", 3 => "ON", 4 => "ALT", 5 => "GND", _ => "?",
            },
            AircraftType = type,
            Wake = WakeCategory.Of(type),
            state.ClearedAltitudeFt,
            state.Runway,
            AssignedStand = state.Gate,
            radio.Active,
            radio.Thinking,
            Speaking = voice?.Speaking ?? false,
            Brain = radio.Brain?.Name,
            radio.Problem,
            Voice = voice is null ? null : new { voice.Muted, options.Voice.Volume },
            // Null when the pilot cannot talk here.
            Microphone = ptt.Active ? new { ptt.Phase, Button = options.Stt.Ptt.Label } : null,
            Frequencies = airport is null ? null : Enum.GetValues<ControllerRole>()
                .SelectMany(role => FrequencyAdvisor.For(airport, role).Take(4).Select(f => new { Role = role, f.Name, Frequency = RadioFrequency.Format(f.Khz) }))
                // Departures are often worked by approach, which is listed on its own.
                .DistinctBy(f => f.Frequency),
            Plan = plan is null ? null : new
            {
                plan.Origin, plan.OriginRunway, plan.Destination, plan.DestinationRunway, plan.Route, plan.Sid, plan.Star, plan.CruiseAltitudeFt,
                TopOfDescentNm = plan.TopOfDescent is { } tod && t is not null
                    ? (int?)Math.Round(Geo.DistanceNm(t.Latitude, t.Longitude, tod.Latitude, tod.Longitude)) : null,
            },
            Traffic = t is null ? null : sim.Traffic.Where(a => a.IsMoving).Select(a => TrafficPicture.Relate(a, t))
                .Where(a => a.DistanceNm <= TrafficRadiusNm).OrderBy(a => a.DistanceNm).Take(TrafficRows)
                .Select(a => new
                {
                    a.Aircraft.Label, a.Clock, DistanceNm = Math.Round(a.DistanceNm, 1), a.Aircraft.OnGround,
                    AltitudeFt = (int)Math.Round(a.Aircraft.AltitudeFt / 100) * 100, a.Direction,
                }),
        };
    }

    /// <summary>Who would hear the pilot on this radio, whether or not it is the one selected.</summary>
    private object Radio(string name, ComRadio radio, GateResult gate)
    {
        var (state, _, t, _) = atc.Snapshot();
        var silent = new ComRadio(0, 0, false, false);
        var alone = t is null ? gate : FrequencyGate.Evaluate(t with { Com1 = radio with { Transmit = true }, Com2 = silent }, state, options.FrequencyToleranceKhz);
        return new
        {
            Name = name,
            Active = RadioFrequency.Format(radio.ActiveKhz),
            Standby = radio.StandbyKhz > 0 ? RadioFrequency.Format(radio.StandbyKhz) : null,
            Transmit = gate.RadioName == name,
            alone.Status,
        };
    }
}
