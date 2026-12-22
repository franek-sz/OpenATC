using OpenATC.Server.Navigation;

namespace OpenATC.Server.SimConnect;

/// <summary>
/// A small invented airport for mock mode and tests. Runway 11/29 runs west to east, taxiway A along its south side,
/// B leads from the apron to A, and runway 15/33 crosses the eastern part of both.
/// </summary>
public static class MockAirport
{
    public const double Latitude = 52.1658, Longitude = 20.9672;

    public static AirportLayout Create(string icao) => new()
    {
        Icao = icao,
        Name = "Mock",
        Latitude = Latitude,
        Longitude = Longitude,
        ElevationFt = 362,
        MagneticVariationDeg = 6,
        TransitionAltitudeFt = 6500,
        Runways =
        [
            Runway.FromCenter("11", "29", new(0, 0), 90, 3000, 50),
            Runway.FromCenter("15", "33", new(1000, 0), 180, 2000, 50),
        ],
        Frequencies =
        [
            new(FrequencyType.Clearance, 121_605, "MOCK"), new(FrequencyType.Ground, 121_905, "MOCK"),
            new(FrequencyType.Ground, 131_375, "TERMINAL RAMP"), new(FrequencyType.Tower, 118_305, "MOCK"),
            new(FrequencyType.Approach, 125_055, "MOCK"), new(FrequencyType.Approach, 128_805, "MOCK"),
        ],
        TaxiPoints =
        [
            new(new(-1450, -100), true),   // 0: holding point 11
            new(new(-1450, -200), false),  // 1: west end of A
            new(new(0, -200), false),      // 2: A and B
            new(new(1450, -200), false),   // 3: east end of A
            new(new(1450, -100), true),    // 4: holding point 29
            new(new(0, -500), false),      // 5: apron
            new(new(1450, 0), false),      // 6: on the runway, east end
        ],
        Stands =
        [
            new("1", StandType.GateMedium, new(-100, -600), 18),
            new("2", StandType.GateMedium, new(-50, -600), 18),
            new("3", StandType.GateHeavy, new(60, -600), 36),
            new("4", StandType.GateSmall, new(150, -600), 10),
            new("C5", StandType.GateHeavy, new(300, -600), 41),
            new("6", StandType.Vehicle, new(400, -600), 50),
        ],
        TaxiPaths =
        [
            new(PathType.Path, 0, 1, "A1"), new(PathType.Path, 1, 2, "A"), new(PathType.Path, 2, 3, "A"), new(PathType.Path, 3, 4, "A5"),
            new(PathType.Path, 2, 5, "B"), new(PathType.Path, 4, 6, "A5"),
            new(PathType.Vehicle, 5, 1, "V"), new(PathType.Closed, 5, 0, "X"),
            new(PathType.Parking, 5, 0, ""), new(PathType.Parking, 5, 1, ""), new(PathType.Parking, 5, 2, ""),
            new(PathType.Parking, 5, 3, ""), new(PathType.Parking, 5, 4, ""),
        ],
    };
}
