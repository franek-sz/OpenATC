namespace OpenATC.Server.Navigation;

/// <summary>A position in metres east (X) and north (Y) of an airport's reference point.</summary>
public readonly record struct LocalPoint(double X, double Y)
{
    public double DistanceTo(LocalPoint other) => Math.Sqrt(Math.Pow(X - other.X, 2) + Math.Pow(Y - other.Y, 2));
}

public static class Geo
{
    public const double MetersPerNm = 1852;
    public const double FeetPerMeter = 3.280839895;
    private const double EarthRadiusM = 6_371_000;

    public static double DistanceNm(double lat1, double lon1, double lat2, double lon2)
    {
        var dLat = Radians(lat2 - lat1);
        var dLon = Radians(lon2 - lon1);
        var a = Math.Pow(Math.Sin(dLat / 2), 2)
            + Math.Cos(Radians(lat1)) * Math.Cos(Radians(lat2)) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 2 * EarthRadiusM * Math.Asin(Math.Min(1, Math.Sqrt(a))) / MetersPerNm;
    }

    public static double BearingTrue(double lat1, double lon1, double lat2, double lon2)
    {
        var dLon = Radians(lon2 - lon1);
        var y = Math.Sin(dLon) * Math.Cos(Radians(lat2));
        var x = Math.Cos(Radians(lat1)) * Math.Sin(Radians(lat2))
            - Math.Sin(Radians(lat1)) * Math.Cos(Radians(lat2)) * Math.Cos(dLon);
        return Normalize(Math.Atan2(y, x) * 180 / Math.PI);
    }

    /// <summary>Accurate to a metre or so within an airport, and good enough for a final approach.</summary>
    public static LocalPoint ToLocal(double originLat, double originLon, double lat, double lon) => new(
        Radians(NormalizeSigned(lon - originLon)) * EarthRadiusM * Math.Cos(Radians(originLat)),
        Radians(lat - originLat) * EarthRadiusM);

    public static double Normalize(double degrees) => (degrees % 360 + 360) % 360;
    public static double AngleBetween(double a, double b) => Math.Abs(NormalizeSigned(a - b));
    public static int ClockPosition(double relativeBearing)
    {
        var clock = (int)Math.Round(Normalize(relativeBearing) / 30) % 12;
        return clock == 0 ? 12 : clock;
    }

    public static double Radians(double degrees) => degrees * Math.PI / 180;

    private static double NormalizeSigned(double degrees)
    {
        var d = Normalize(degrees);
        return d > 180 ? d - 360 : d;
    }
}
