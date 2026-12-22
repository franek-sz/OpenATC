namespace OpenATC.Server.SimConnect;

/// <summary>One COM radio as set in the cockpit. Station fields come from the sim and may be empty.</summary>
public sealed record ComRadio(
    int ActiveKhz,
    int StandbyKhz,
    bool Transmit,
    bool Receive,
    string StationIdent = "",
    string StationType = "");

public sealed record AircraftTelemetry
{
    public required DateTimeOffset ReceivedAt { get; init; }

    public double Latitude { get; init; }
    public double Longitude { get; init; }
    public double IndicatedAltitudeFt { get; init; }
    public double AltitudeMslFt { get; init; }
    public double AltitudeAglFt { get; init; }
    public double IndicatedAirspeedKt { get; init; }
    public double GroundSpeedKt { get; init; }
    public double VerticalSpeedFpm { get; init; }
    public double HeadingMagneticDeg { get; init; }
    public double MagneticVariationDeg { get; init; }
    public bool OnGround { get; init; }
    public double WingspanM { get; init; }

    public required ComRadio Com1 { get; init; }
    public required ComRadio Com2 { get; init; }

    public string Squawk { get; init; } = "0000";
    public int TransponderState { get; init; }

    public double WindSpeedKt { get; init; }
    public double WindDirectionTrueDeg { get; init; }
    public double SeaLevelPressureHpa { get; init; }
    public double TemperatureC { get; init; }

    public string Title { get; init; } = "";
    public string Model { get; init; } = "";
    public string AtcId { get; init; } = "";
    public string AtcAirline { get; init; } = "";
    public string AtcFlightNumber { get; init; } = "";

    public double HeadingTrueDeg => (HeadingMagneticDeg + MagneticVariationDeg + 360) % 360;

    /// <summary>
    /// With no flight loaded, MSFS still reports an aircraft, parked on the equator at 90° E (or 0° E).
    /// Both spots are open ocean, so a real flight is never mistaken for the menu.
    /// </summary>
    public bool IsMenuPlaceholder =>
        Math.Abs(Latitude) < 0.01 && (Math.Abs(Longitude) < 0.01 || Math.Abs(Longitude - 90) < 0.01);
}
