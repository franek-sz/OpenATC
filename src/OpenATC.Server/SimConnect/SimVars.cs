using System.Buffers.Binary;
using System.Text;
using OpenATC.Server.Services;

namespace OpenATC.Server.SimConnect;

/// <summary>
/// The simulation variables OpenATC subscribes to. A variable's position is its SimConnect datum ID.
/// Data arrives tagged with those IDs, so a variable the sim rejects is simply missing and
/// cannot shift the values that follow it.
/// </summary>
public static class SimVars
{
    public const int TextLength = 256;

    /// <summary>Documented COM station types. The sim fills in placeholder words when no station is tuned.</summary>
    private static readonly HashSet<string> StationTypes =
        ["ATIS", "UNI", "CTAF", "GND", "TWR", "CLR", "APPR", "DEP", "FSS", "AWS"];

    public sealed record Variable(string Name, string? Unit)
    {
        public bool IsText => Unit is null;
    }

    public static readonly IReadOnlyList<Variable> All =
    [
        new("PLANE LATITUDE", "degrees"),
        new("PLANE LONGITUDE", "degrees"),
        new("INDICATED ALTITUDE", "feet"),
        new("PLANE ALT ABOVE GROUND", "feet"),
        new("AIRSPEED INDICATED", "knots"),
        new("GROUND VELOCITY", "knots"),
        new("VERTICAL SPEED", "feet per minute"),
        new("PLANE HEADING DEGREES MAGNETIC", "degrees"),
        new("MAGVAR", "degrees"),
        new("SIM ON GROUND", "bool"),
        new("COM ACTIVE FREQUENCY:1", "MHz"),
        new("COM STANDBY FREQUENCY:1", "MHz"),
        new("COM TRANSMIT:1", "bool"),
        new("COM RECEIVE:1", "bool"),
        new("COM ACTIVE FREQUENCY:2", "MHz"),
        new("COM STANDBY FREQUENCY:2", "MHz"),
        new("COM TRANSMIT:2", "bool"),
        new("COM RECEIVE:2", "bool"),
        new("TRANSPONDER CODE:1", "Bco16"),
        new("TRANSPONDER STATE:1", "enum"),
        new("AMBIENT WIND VELOCITY", "knots"),
        new("AMBIENT WIND DIRECTION", "degrees"),
        new("SEA LEVEL PRESSURE", "millibars"),
        new("AMBIENT TEMPERATURE", "celsius"),
        new("COM ACTIVE FREQ IDENT:1", null),
        new("COM ACTIVE FREQ TYPE:1", null),
        new("COM ACTIVE FREQ IDENT:2", null),
        new("COM ACTIVE FREQ TYPE:2", null),
        new("TITLE", null),
        new("ATC ID", null),
        new("ATC AIRLINE", null),
        new("ATC FLIGHT NUMBER", null),
        new("ATC MODEL", null),
        new("PLANE ALTITUDE", "feet"),
        new("WING SPAN", "meters"),
    ];

    /// <summary>Decodes the payload of a tagged SIMCONNECT_RECV_SIMOBJECT_DATA message.</summary>
    public static AircraftTelemetry Decode(ReadOnlySpan<byte> data, int count, DateTimeOffset receivedAt)
    {
        var numbers = new Dictionary<string, double>();
        var texts = new Dictionary<string, string>();

        for (var i = 0; i < count && data.Length >= 4; i++)
        {
            var id = BinaryPrimitives.ReadUInt32LittleEndian(data);
            data = data[4..];
            if (id >= All.Count) break;

            var variable = All[(int)id];
            var size = variable.IsText ? TextLength : sizeof(double);
            if (data.Length < size) break;

            if (variable.IsText) texts[variable.Name] = ReadText(data[..size]);
            else numbers[variable.Name] = BinaryPrimitives.ReadDoubleLittleEndian(data);
            data = data[size..];
        }

        return new AircraftTelemetry
        {
            ReceivedAt = receivedAt,
            Latitude = Number("PLANE LATITUDE"),
            Longitude = Number("PLANE LONGITUDE"),
            IndicatedAltitudeFt = Number("INDICATED ALTITUDE"),
            AltitudeMslFt = Number("PLANE ALTITUDE"),
            AltitudeAglFt = Number("PLANE ALT ABOVE GROUND"),
            IndicatedAirspeedKt = Number("AIRSPEED INDICATED"),
            GroundSpeedKt = Number("GROUND VELOCITY"),
            VerticalSpeedFpm = Number("VERTICAL SPEED"),
            HeadingMagneticDeg = Number("PLANE HEADING DEGREES MAGNETIC"),
            MagneticVariationDeg = Number("MAGVAR"),
            OnGround = Flag("SIM ON GROUND"),
            WingspanM = Number("WING SPAN"),
            Com1 = Radio(1),
            Com2 = Radio(2),
            Squawk = ((int)Number("TRANSPONDER CODE:1")).ToString("X4"),
            TransponderState = (int)Number("TRANSPONDER STATE:1"),
            WindSpeedKt = Number("AMBIENT WIND VELOCITY"),
            WindDirectionTrueDeg = Number("AMBIENT WIND DIRECTION"),
            SeaLevelPressureHpa = Number("SEA LEVEL PRESSURE"),
            TemperatureC = Number("AMBIENT TEMPERATURE"),
            Title = Text("TITLE"),
            Model = Text("ATC MODEL"),
            AtcId = Text("ATC ID"),
            AtcAirline = Text("ATC AIRLINE"),
            AtcFlightNumber = Text("ATC FLIGHT NUMBER"),
        };

        double Number(string name) => numbers.GetValueOrDefault(name);
        bool Flag(string name) => Number(name) != 0;
        string Text(string name) => texts.GetValueOrDefault(name, "");
        ComRadio Radio(int n)
        {
            var type = Text($"COM ACTIVE FREQ TYPE:{n}");
            var known = StationTypes.Contains(type);
            return new(
                RadioFrequency.ToKhz(Number($"COM ACTIVE FREQUENCY:{n}")),
                RadioFrequency.ToKhz(Number($"COM STANDBY FREQUENCY:{n}")),
                Flag($"COM TRANSMIT:{n}"),
                Flag($"COM RECEIVE:{n}"),
                known ? Text($"COM ACTIVE FREQ IDENT:{n}") : "",
                known ? type : "");
        }
    }

    private static string ReadText(ReadOnlySpan<byte> bytes)
    {
        var end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]).Trim();
    }
}
