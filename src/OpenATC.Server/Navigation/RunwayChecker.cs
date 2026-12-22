using OpenATC.Server.SimConnect;

namespace OpenATC.Server.Navigation;

public enum RunwayAdvice { CLEAR, IMMEDIATE_DEPARTURE_ONLY, HOLD_SHORT }

public sealed record FinalTraffic(TrafficAircraft Aircraft, string Runway, double DistanceNm);

public sealed record RunwayStatus(
    string Runway,
    RunwayAdvice Advice,
    IReadOnlyList<TrafficAircraft> OnRunway,
    IReadOnlyList<FinalTraffic> OnFinal,
    IReadOnlyList<FinalTraffic> OnFinalForCrossingRunway);

public static class RunwayChecker
{
    private const double FinalLengthNm = 5;
    private const double HoldShortWithinNm = 3;

    public static RunwayStatus Check(AirportLayout airport, RunwayEnd end, IEnumerable<TrafficAircraft> traffic)
    {
        var aircraft = traffic.ToList();
        var runway = airport.Runways.First(r => r.Ends.Contains(end));
        var onRunway = aircraft.Where(t => t.AltitudeAglFt < 200 && end.Contains(airport.ToLocal(t.Latitude, t.Longitude))).ToList();
        var onFinal = Finals(airport, runway, aircraft);

        var crossing = airport.Runways
            .Where(r => r != runway && end.IsCrossedBy(r.Primary.Threshold, r.Secondary.Threshold))
            .SelectMany(r => Finals(airport, r, aircraft))
            .Where(f => f.DistanceNm <= HoldShortWithinNm)
            .ToList();

        var advice = onRunway.Count > 0 || crossing.Count > 0 || onFinal.Any(f => f.DistanceNm <= HoldShortWithinNm)
            ? RunwayAdvice.HOLD_SHORT
            : onFinal.Count > 0 ? RunwayAdvice.IMMEDIATE_DEPARTURE_ONLY : RunwayAdvice.CLEAR;
        return new(end.Name, advice, onRunway, onFinal, crossing);
    }

    public static Runway? RunwayUnder(AirportLayout airport, double latitude, double longitude) =>
        airport.Runways.FirstOrDefault(r => r.Primary.Contains(airport.ToLocal(latitude, longitude), marginM: 5));

    private static List<FinalTraffic> Finals(AirportLayout airport, Runway runway, List<TrafficAircraft> traffic) =>
    [
        .. from end in runway.Ends
           from t in traffic
           where !t.OnGround && t.AltitudeAglFt < 2500 && t.VerticalSpeedFpm < 200
           where Geo.AngleBetween(t.HeadingTrueDeg, end.HeadingTrue) <= 15
           let position = airport.ToLocal(t.Latitude, t.Longitude)
           let distance = -end.Along(position)
           where distance > 0 && distance <= FinalLengthNm * Geo.MetersPerNm
           where Math.Abs(end.Across(position)) <= 200 + distance * 0.1
           orderby distance
           select new FinalTraffic(t, end.Name, distance / Geo.MetersPerNm),
    ];
}
