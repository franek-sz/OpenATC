namespace OpenATC.Server.SimConnect;

/// <summary>Variables read from every other aircraft. Order matters: this data arrives untagged.</summary>
internal static class TrafficVars
{
    private const int TextLength = 128;
    private const int NumberCount = 10;

    public static readonly IReadOnlyList<SimVars.Variable> All =
    [
        new("PLANE LATITUDE", "degrees"),
        new("PLANE LONGITUDE", "degrees"),
        new("PLANE ALTITUDE", "feet"),
        new("PLANE ALT ABOVE GROUND", "feet"),
        new("PLANE HEADING DEGREES TRUE", "degrees"),
        new("GROUND VELOCITY", "knots"),
        new("VERTICAL SPEED", "feet per minute"),
        new("SIM ON GROUND", "bool"),
        new("WING SPAN", "meters"),
        new("IS USER SIM", "bool"),
        new("ATC ID", null),
        new("ATC AIRLINE", null),
        new("ATC FLIGHT NUMBER", null),
        new("ATC MODEL", null),
        new("TITLE", null),
    ];

    public static readonly int Size = NumberCount * sizeof(double) + (All.Count - NumberCount) * TextLength;

    /// <summary>Null if the size is wrong, which means the sim rejected a variable and every offset is off.</summary>
    public static TrafficAircraft? Decode(uint objectId, ReadOnlySpan<byte> data)
    {
        if (data.Length < Size) return null;
        var r = new PayloadReader(data);
        return new TrafficAircraft
        {
            ObjectId = objectId,
            Latitude = r.Double(),
            Longitude = r.Double(),
            AltitudeFt = r.Double(),
            AltitudeAglFt = r.Double(),
            HeadingTrueDeg = r.Double(),
            GroundSpeedKt = r.Double(),
            VerticalSpeedFpm = r.Double(),
            OnGround = r.Double() != 0,
            WingspanM = r.Double(),
            IsPilot = r.Double() != 0,
            AtcId = r.Text(TextLength),
            Airline = r.Text(TextLength),
            FlightNumber = r.Text(TextLength),
            Model = r.Text(TextLength),
            Title = r.Text(TextLength),
        };
    }
}
