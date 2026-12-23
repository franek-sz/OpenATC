using System.Text.RegularExpressions;

namespace OpenATC.Server.SimConnect;

public sealed partial record TrafficAircraft
{
    public uint ObjectId { get; init; }
    public double Latitude { get; init; }
    public double Longitude { get; init; }
    public double AltitudeFt { get; init; }
    public double AltitudeAglFt { get; init; }
    public double HeadingTrueDeg { get; init; }
    public double GroundSpeedKt { get; init; }
    public double VerticalSpeedFpm { get; init; }
    public bool OnGround { get; init; }
    public double WingspanM { get; init; }
    public bool IsPilot { get; init; }
    public string AtcId { get; init; } = "";
    public string Airline { get; init; } = "";
    public string FlightNumber { get; init; } = "";
    public string Model { get; init; } = "";
    public string Title { get; init; } = "";

    public bool IsMoving => !OnGround || GroundSpeedKt >= 1;

    /// <summary>What a controller would call it: a flight ID, else airline and type, else just the type.</summary>
    public string Label
    {
        get
        {
            var type = AircraftType ?? "aircraft";
            var prefix = Airline.Length > 0 ? Airline : AtcId;
            if (FlightNumber.Length > 0)
            {
                if (prefix.Length == 0) return $"{FlightNumber} ({type})";
                if (prefix.EndsWith(FlightNumber, StringComparison.OrdinalIgnoreCase)) return $"{prefix} ({type})";
                return $"{prefix} {FlightNumber} ({type})";
            }
            if (Airline.Length > 0) return $"{Airline} {type}";
            return AtcId.Length > 0 ? $"{AtcId} ({type})" : type;
        }
    }

    public string? AircraftType => TypeFromModel(Model);

    /// <summary>Aircraft report either a plain type ("B738"), a localized key ("$$:E195"), or a text key ("ATCCOM.AC_MODEL_A20N.0.text").</summary>
    public static string? TypeFromModel(string model)
    {
        var cleaned = model.Trim();
        if (cleaned.StartsWith("$$:", StringComparison.Ordinal)) cleaned = cleaned[3..].Trim();
        var match = ModelKey().Match(cleaned);
        var type = match.Success ? match.Groups[1].Value : cleaned;
        return type.Length is >= 2 and <= 8 ? type.ToUpperInvariant() : null;
    }

    [GeneratedRegex(@"AC_MODEL[ _]([A-Za-z0-9]+)")]
    private static partial Regex ModelKey();
}
