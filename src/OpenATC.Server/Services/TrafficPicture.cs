using OpenATC.Server.Navigation;
using OpenATC.Server.SimConnect;

namespace OpenATC.Server.Services;

public sealed record TrafficTarget(TrafficAircraft Aircraft, double DistanceNm, int Clock, double RelativeAltitudeFt, string Direction);

public static class TrafficPicture
{
    public static TrafficTarget Relate(TrafficAircraft other, AircraftTelemetry pilot)
    {
        var bearing = Geo.BearingTrue(pilot.Latitude, pilot.Longitude, other.Latitude, other.Longitude);
        return new(other,
            Geo.DistanceNm(pilot.Latitude, pilot.Longitude, other.Latitude, other.Longitude),
            Geo.ClockPosition(bearing - pilot.HeadingTrueDeg),
            other.AltitudeFt - pilot.AltitudeMslFt,
            Geo.AngleBetween(other.HeadingTrueDeg, pilot.HeadingTrueDeg) switch
            {
                < 45 => "same direction",
                > 135 => "opposite direction",
                _ => "crossing",
            });
    }

    /// <summary>The nearest aircraft that is going somewhere. In the air, those on the ground do not matter.</summary>
    public static TrafficTarget? Closest(IEnumerable<TrafficAircraft> traffic, AircraftTelemetry pilot, double withinNm) => traffic
        .Where(t => t.IsMoving && (pilot.OnGround || !t.OnGround))
        .Select(t => Relate(t, pilot))
        .Where(t => t.DistanceNm <= withinNm)
        .MinBy(t => t.DistanceNm);

    public static string Describe(TrafficTarget t)
    {
        var level = t.Aircraft.OnGround ? "on the ground"
            : Math.Abs(t.RelativeAltitudeFt) < 100
            ? "same altitude"
            : $"{Math.Round(Math.Abs(t.RelativeAltitudeFt) / 100) * 100:0} ft {(t.RelativeAltitudeFt > 0 ? "above" : "below")}";
        return $"{t.Aircraft.Label}, {t.Clock} o'clock, {t.DistanceNm:0.0} NM, {level}, {t.Direction}";
    }
}
