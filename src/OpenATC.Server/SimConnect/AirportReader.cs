using OpenATC.Server.Navigation;

namespace OpenATC.Server.SimConnect;

/// <summary>Assembles an <see cref="AirportLayout"/> from the messages of one facility data request.</summary>
internal sealed class AirportReader
{
    // SIMCONNECT_FACILITY_DATA_TYPE
    private const uint Airport = 0, RunwayItem = 1, Frequency = 3, Point = 14, Parking = 15, Path = 16, TaxiName = 17;

    /// <summary>Field order must match the reads in <see cref="Add"/>.</summary>
    public static readonly IReadOnlyList<string> Definition =
    [
        "OPEN AIRPORT",
        "LATITUDE", "LONGITUDE", "ALTITUDE", "MAGVAR", "NAME64", "ICAO", "TRANSITION_ALTITUDE",
        "OPEN RUNWAY", "LATITUDE", "LONGITUDE", "HEADING", "LENGTH", "WIDTH",
        "PRIMARY_NUMBER", "PRIMARY_DESIGNATOR", "SECONDARY_NUMBER", "SECONDARY_DESIGNATOR", "CLOSE RUNWAY",
        "OPEN FREQUENCY", "TYPE", "FREQUENCY", "NAME", "CLOSE FREQUENCY",
        "OPEN TAXI_POINT", "TYPE", "BIAS_X", "BIAS_Z", "CLOSE TAXI_POINT",
        "OPEN TAXI_PARKING", "TYPE", "NAME", "SUFFIX", "NUMBER", "RADIUS", "BIAS_X", "BIAS_Z", "CLOSE TAXI_PARKING",
        "OPEN TAXI_PATH", "TYPE", "START", "END", "NAME_INDEX", "CLOSE TAXI_PATH",
        "OPEN TAXI_NAME", "NAME", "CLOSE TAXI_NAME",
        "CLOSE AIRPORT",
    ];

    private AirportLayout? _airport;
    private readonly List<(double Lat, double Lon, float Heading, float Length, float Width, string Primary, string Secondary)> _runways = [];
    private readonly List<AirportFrequency> _frequencies = [];
    // Paths refer to these by index, so they are stored by the index the sim gives rather than by arrival.
    private readonly SortedDictionary<uint, TaxiPoint> _points = [];
    private readonly SortedDictionary<uint, Stand> _stands = [];
    private readonly SortedDictionary<uint, string> _names = [];
    private readonly List<(PathType Type, int Start, int End, uint Name)> _paths = [];

    public void Add(uint type, uint index, ReadOnlySpan<byte> data)
    {
        var r = new PayloadReader(data);
        switch (type)
        {
            case Airport:
                double lat = r.Double(), lon = r.Double(), altitude = r.Double();
                var westVariation = r.Float();
                string name = r.Text(64), icao = r.Text(8);
                var transition = r.Float() * Geo.FeetPerMeter;
                _airport = new AirportLayout
                {
                    Icao = icao,
                    Name = name,
                    Latitude = lat,
                    Longitude = lon,
                    ElevationFt = altitude * Geo.FeetPerMeter,
                    // Airports store variation as degrees west (Warsaw, 7 east, reads 353), unlike the aircraft's MAGVAR.
                    MagneticVariationDeg = westVariation > 180 ? 360 - westVariation : -westVariation,
                    TransitionAltitudeFt = transition > 0 ? (int)(Math.Round(transition / 100) * 100) : null,
                };
                break;

            case RunwayItem:
                _runways.Add((r.Double(), r.Double(), r.Float(), r.Float(), r.Float(),
                    RunwayName(r.Int(), r.Int()), RunwayName(r.Int(), r.Int())));
                break;

            case Frequency:
                _frequencies.Add(new((FrequencyType)r.Int(), r.Int() / 1000, r.Text(64)));
                break;

            case Point:
                var holdShort = r.Int() is 2 or 4 or 5 or 6;
                _points[index] = new(new(r.Float(), r.Float()), holdShort);
                break;

            case Parking:
                var standType = (StandType)r.Int();
                int prefix = r.Int(), suffix = r.Int();
                var number = r.UInt();
                var radius = r.Float();
                _stands[index] = new($"{Letter(prefix)}{number}{Letter(suffix)}", standType, new(r.Float(), r.Float()), radius);
                break;

            case Path:
                _paths.Add(((PathType)r.Int(), r.Int(), r.Int(), r.UInt()));
                break;

            case TaxiName:
                _names[index] = r.Text(32);
                break;
        }
    }

    public AirportLayout? Build() => _airport is null ? null : _airport with
    {
        Runways = [.. _runways.Select(r => Runway.FromCenter(r.Primary, r.Secondary, _airport.ToLocal(r.Lat, r.Lon), r.Heading, r.Length, r.Width))],
        Frequencies = _frequencies,
        TaxiPoints = [.. _points.Values],
        Stands = [.. _stands.Values],
        TaxiPaths = [.. _paths.Select(p => new TaxiPath(p.Type, p.Start, p.End, _names.GetValueOrDefault(p.Name, "")))],
    };

    private static string RunwayName(int number, int designator) =>
        $"{number:00}{designator switch { 1 => "L", 2 => "R", 3 => "C", _ => "" }}";

    /// <summary>12 to 37 are gates A to Z. Lower values are generic words such as "parking" that nobody says.</summary>
    private static string Letter(int code) => code is >= 12 and <= 37 ? ((char)('A' + code - 12)).ToString() : "";
}
