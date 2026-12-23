using System.Text.RegularExpressions;

namespace OpenATC.Server.Navigation;

/// <summary>Values match the simulator's FREQUENCY.TYPE.</summary>
public enum FrequencyType
{
    None, Atis, Multicom, Unicom, Ctaf, Ground, Tower, Clearance, Approach, Departure,
    Center, Fss, Awos, Asos, ClearancePreTaxi, RemoteClearance,
}

/// <summary>Values match the simulator's TAXI_PATH.TYPE.</summary>
public enum PathType { None, Taxi, Runway, Parking, Path, Closed, Vehicle, Road, PaintedLine }

/// <summary>Values match the simulator's TAXI_PARKING.TYPE.</summary>
public enum StandType
{
    None, RampGa, RampGaSmall, RampGaMedium, RampGaLarge, RampCargo, RampMilitaryCargo, RampMilitaryCombat,
    GateSmall, GateMedium, GateHeavy, DockGa, Fuel, Vehicle, RampGaExtra, GateExtra,
}

public sealed record AirportFrequency(FrequencyType Type, int Khz, string Name);
public sealed record TaxiPoint(LocalPoint Position, bool HoldShort);
public sealed record Stand(string Name, StandType Type, LocalPoint Position, double RadiusM);

/// <param name="End">A taxi point index, or a stand index when <paramref name="Type"/> is Parking.</param>
public sealed record TaxiPath(PathType Type, int Start, int End, string Name);

/// <summary>One direction of a runway.</summary>
public sealed record RunwayEnd(string Name, LocalPoint Threshold, double HeadingTrue, double LengthM, double WidthM)
{
    /// <summary>Metres past the threshold in the landing direction; negative is on the approach side.</summary>
    public double Along(LocalPoint p) =>
        (p.X - Threshold.X) * Math.Sin(Geo.Radians(HeadingTrue)) + (p.Y - Threshold.Y) * Math.Cos(Geo.Radians(HeadingTrue));

    /// <summary>Metres right of the centreline.</summary>
    public double Across(LocalPoint p) =>
        (p.X - Threshold.X) * Math.Cos(Geo.Radians(HeadingTrue)) - (p.Y - Threshold.Y) * Math.Sin(Geo.Radians(HeadingTrue));

    public bool Contains(LocalPoint p, double marginM = 0) =>
        Math.Abs(Across(p)) <= WidthM / 2 + marginM && Along(p) >= -60 && Along(p) <= LengthM + 60;

    /// <summary>True if the straight line between the points passes over the runway's centreline.</summary>
    public bool IsCrossedBy(LocalPoint a, LocalPoint b)
    {
        double sideA = Across(a), sideB = Across(b);
        if (sideA * sideB >= 0) return false;
        var along = Along(a) + (Along(b) - Along(a)) * (sideA / (sideA - sideB));
        return along >= 0 && along <= LengthM;
    }
}

public sealed record Runway(RunwayEnd Primary, RunwayEnd Secondary)
{
    public IEnumerable<RunwayEnd> Ends => [Primary, Secondary];
    public string Name => $"{Primary.Name}/{Secondary.Name}";

    public static Runway FromCenter(string primary, string secondary, LocalPoint center, double headingTrue, double lengthM, double widthM)
    {
        var dx = Math.Sin(Geo.Radians(headingTrue)) * lengthM / 2;
        var dy = Math.Cos(Geo.Radians(headingTrue)) * lengthM / 2;
        return new(
            new(primary, new(center.X - dx, center.Y - dy), headingTrue, lengthM, widthM),
            new(secondary, new(center.X + dx, center.Y + dy), Geo.Normalize(headingTrue + 180), lengthM, widthM));
    }
}

/// <summary>An airport as it exists in the scenery the simulator has loaded.</summary>
public sealed partial record AirportLayout
{
    public required string Icao { get; init; }
    public required string Name { get; init; }
    public required double Latitude { get; init; }
    public required double Longitude { get; init; }
    public double ElevationFt { get; init; }

    /// <summary>East is positive.</summary>
    public double MagneticVariationDeg { get; init; }

    /// <summary>Null when the scenery does not define one.</summary>
    public int? TransitionAltitudeFt { get; init; }

    public IReadOnlyList<Runway> Runways { get; init; } = [];
    public IReadOnlyList<AirportFrequency> Frequencies { get; init; } = [];
    public IReadOnlyList<TaxiPoint> TaxiPoints { get; init; } = [];
    public IReadOnlyList<Stand> Stands { get; init; } = [];
    public IReadOnlyList<TaxiPath> TaxiPaths { get; init; } = [];

    public LocalPoint ToLocal(double latitude, double longitude) => Geo.ToLocal(Latitude, Longitude, latitude, longitude);

    public RunwayEnd? FindRunway(string? name) =>
        NormalizeRunway(name) is { } id ? Runways.SelectMany(r => r.Ends).FirstOrDefault(e => e.Name == id) : null;

    public int HeadingMagnetic(RunwayEnd end) =>
        (int)Math.Round(Geo.Normalize(end.HeadingTrue - MagneticVariationDeg)) is var heading and > 0 ? heading : 360;

    /// <summary>"rwy 5l" and "05L" both become "05L"; null if it is not a runway designator.</summary>
    public static string? NormalizeRunway(string? value)
    {
        var match = RunwayPattern().Match(value?.Trim() ?? "");
        return match.Success && int.Parse(match.Groups[1].ValueSpan) is >= 1 and <= 36 and var number
            ? $"{number:00}{match.Groups[2].Value.ToUpperInvariant()}"
            : null;
    }

    [GeneratedRegex(@"^(?:RWY\s*|RUNWAY\s*)?(\d{1,2})([LCR]?)$", RegexOptions.IgnoreCase)]
    private static partial Regex RunwayPattern();
}
