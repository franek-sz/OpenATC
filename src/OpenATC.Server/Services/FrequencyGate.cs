using System.Text.Json.Serialization;
using OpenATC.Server.SimConnect;

namespace OpenATC.Server.Services;

[JsonConverter(typeof(JsonStringEnumConverter<RadioStatus>))]
public enum RadioStatus { OK, WRONG_PREVIOUS, NO_RESPONSE, SIM_DISCONNECTED }

/// <param name="RadioName">COM1 or COM2: the radio the pilot is transmitting on.</param>
/// <param name="InitialContact">No controller is assigned yet, so any staffed frequency may answer.</param>
public sealed record GateResult(RadioStatus Status, string RadioName, ComRadio? Radio, bool InitialContact = false);

/// <summary>Decides who, if anyone, hears a transmission made on the radio currently selected in the cockpit.</summary>
public static class FrequencyGate
{
    public static GateResult Evaluate(AircraftTelemetry? telemetry, AtcState state, int toleranceKhz)
    {
        if (telemetry is null) return new(RadioStatus.SIM_DISCONNECTED, "", null);

        var radios = new List<(string Name, ComRadio Radio)>();
        if (telemetry.Com1.Transmit) radios.Add(("COM1", telemetry.Com1));
        if (telemetry.Com2.Transmit) radios.Add(("COM2", telemetry.Com2));
        // Some add-on audio panels never report a transmit selection; COM1 is the sensible reading then.
        if (radios.Count == 0) radios.Add(("COM1", telemetry.Com1));

        if (state.Controller is null)
        {
            var (name, radio) = radios[0];
            var answered = radio.ActiveKhz > 0 && !IsAutomatedBroadcast(radio);
            return new(answered ? RadioStatus.OK : RadioStatus.NO_RESPONSE, name, radio, InitialContact: answered);
        }

        foreach (var (name, radio) in radios)
            if (Matches(radio, state.Controller)) return new(RadioStatus.OK, name, radio);
        foreach (var (name, radio) in radios)
            if (Matches(radio, state.PreviousController)) return new(RadioStatus.WRONG_PREVIOUS, name, radio);

        return new(RadioStatus.NO_RESPONSE, radios[0].Name, radios[0].Radio);

        bool Matches(ComRadio radio, ControllerStation? station) =>
            station is not null && Math.Abs(radio.ActiveKhz - station.Khz) <= toleranceKhz;
    }

    private static bool IsAutomatedBroadcast(ComRadio radio) =>
        radio.StationType.ToUpperInvariant() is "ATIS" or "AWS";
}
