using OpenATC.Server.Navigation;
using OpenATC.Server.SimConnect;

namespace OpenATC.Tests;

public class NavigationTests
{
    private static readonly AirportLayout Airport = MockAirport.Create("EPWA");
    private static readonly LocalPoint Apron = new(0, -500);

    /// <summary>An aircraft at a position given in metres from the airport's reference point.</summary>
    internal static TrafficAircraft At(double x, double y, bool onGround = true, double heading = 90, double agl = 0, double vs = 0, double span = 35.8, string airline = "Lufthansa")
    {
        const double radius = 6_371_000;
        return new()
        {
            Latitude = MockAirport.Latitude + y / radius * 180 / Math.PI,
            Longitude = MockAirport.Longitude + x / (radius * Math.Cos(Geo.Radians(MockAirport.Latitude))) * 180 / Math.PI,
            OnGround = onGround, HeadingTrueDeg = heading, AltitudeAglFt = agl, AltitudeFt = 362 + agl,
            VerticalSpeedFpm = vs, WingspanM = span, Airline = airline, Model = "A320",
        };
    }

    private static RunwayStatus Check(string runway, params TrafficAircraft[] traffic) =>
        RunwayChecker.Check(Airport, Airport.FindRunway(runway)!, traffic);

    [Fact]
    public void RunwayGeometry()
    {
        var end = Airport.FindRunway("rwy 11")!;
        Assert.Equal(-1500, end.Threshold.X, 1);
        Assert.Equal(1500, end.Along(new(0, 0)), 1);
        Assert.Equal(100, end.Across(new(0, -100)), 1);
        Assert.Equal(270, Airport.FindRunway("29")!.HeadingTrue, 1);
        Assert.Null(Airport.FindRunway("05L"));
    }

    [Fact]
    public void ClearRunway()
    {
        // Holding short, flying the other way, too high, and climbing out: none of them matter.
        Assert.Equal(RunwayAdvice.CLEAR, Check("11", At(-1450, -100), At(-5000, 0, false, 270, 1000, -700),
            At(-5000, 0, false, 90, 4000, -700), At(-5000, 0, false, 90, 1000, 1500)).Advice);
    }

    [Fact]
    public void OccupiedRunwayAndShortFinalMeanHoldShort()
    {
        Assert.Single(Check("11", At(500, 5)).OnRunway);
        Assert.Equal(RunwayAdvice.HOLD_SHORT, Check("11", At(500, 5)).Advice);

        var final = Check("11", At(-1500 - 2 * 1852, 0, false, 92, 650, -700));
        Assert.Equal(RunwayAdvice.HOLD_SHORT, final.Advice);
        Assert.Equal(2, final.OnFinal.Single().DistanceNm, 1);
    }

    [Fact]
    public void DistantFinalAllowsAnImmediateDeparture() =>
        Assert.Equal(RunwayAdvice.IMMEDIATE_DEPARTURE_ONLY, Check("11", At(-1500 - 4 * 1852, 0, false, 90, 1300, -700)).Advice);

    [Fact]
    public void OppositeAndCrossingTrafficCount()
    {
        Assert.Equal("29", Check("11", At(1500 + 2 * 1852, 0, false, 270, 650, -700)).OnFinal.Single().Runway);
        var crossing = Check("11", At(1000, 1000 + 2 * 1852, false, 180, 650, -700));
        Assert.Equal((RunwayAdvice.HOLD_SHORT, "15"), (crossing.Advice, crossing.OnFinalForCrossingRunway.Single().Runway));
    }

    [Fact]
    public void RoutesToTheHoldingPointAndCollapsesNames()
    {
        var route = new TaxiRouter(Airport).ToRunway(new(-100, -600), 0, Airport.FindRunway("11")!);
        Assert.Equal((RoutingStatus.OK, "B A A1"), (route.Status, string.Join(' ', route.Taxiways)));
        Assert.Empty(route.CrossesRunways);
    }

    [Fact]
    public void ReportsCrossedRunways()
    {
        var route = new TaxiRouter(Airport).ToRunway(new(-100, -600), 0, Airport.FindRunway("29")!);
        Assert.Equal("B A A5", string.Join(' ', route.Taxiways));
        Assert.Equal(["15/33"], route.CrossesRunways);
    }

    [Fact]
    public void RoutesFromTheRunwayToAStand()
    {
        var stand = Airport.Stands.Single(s => s.Name == "3");
        var route = new TaxiRouter(Airport).ToStand(new(1445, 0), 90, stand);
        Assert.Equal("A5 A B", string.Join(' ', route.Taxiways));
        // Vacating 11/29 is not a crossing; passing 15/33 on the way is.
        Assert.Equal(["15/33"], route.CrossesRunways);
    }

    [Fact]
    public void BrokenSceneryFallsBack()
    {
        var runway = Airport.FindRunway("11")!;
        RoutingStatus Status(AirportLayout a) => new TaxiRouter(a).ToRunway(Apron, 0, runway).Status;

        Assert.Equal(RoutingStatus.FALLBACK_PREFERRED_ROUTE, Status(Airport with { TaxiPaths = [] }));
        Assert.Equal(RoutingStatus.FALLBACK_PREFERRED_ROUTE, Status(Airport with { TaxiPaths = [.. Airport.TaxiPaths.Where(p => p.Name != "A")] }));
        Assert.Equal(RoutingStatus.FALLBACK_PREFERRED_ROUTE, Status(Airport with { TaxiPaths = [.. Airport.TaxiPaths.Select(p => p with { Name = "" })] }));
        Assert.Equal(RoutingStatus.FALLBACK_PREFERRED_ROUTE, Status(Airport with { TaxiPoints = [.. Airport.TaxiPoints.Select(p => p with { HoldShort = false })] }));
    }

    [Theory]
    [InlineData(35.8, 18)]
    [InlineData(64.75, 33)]
    [InlineData(79.8, 40)]
    public void RequiredRadiusComesFromTheWingspan(double span, double radius) => Assert.Equal(radius, GateAllocator.RequiredRadius(span));

    private static string Gates(double span, params TrafficAircraft[] traffic) =>
        string.Join(' ', GateAllocator.Find(Airport, GateAllocator.RequiredRadius(span), traffic, Apron).Select(o => o.Stand.Name + (o.TightFit ? "*" : "")));

    [Fact]
    public void GatesFitTheAircraft()
    {
        Assert.StartsWith("2 1", Gates(35.8));
        Assert.Equal("C5 3*", Gates(79.8));
        Assert.Equal("3 C5", Gates(64.75));
    }

    [Fact]
    public void OccupiedGatesAreSkipped()
    {
        Assert.StartsWith("1 ", Gates(35.8, At(-50, -600)));
        Assert.DoesNotContain("C5", Gates(79.8, At(302, -598)));
        // An airborne aircraft overhead occupies nothing.
        Assert.StartsWith("2 1", Gates(35.8, At(-50, -600, onGround: false, agl: 900)));
    }

    [Theory]
    [InlineData("Gate C05", 79.8, GateVerdict.AVAILABLE)]
    [InlineData("stand 1", 79.8, GateVerdict.TOO_SMALL)]
    [InlineData("4", 35.8, GateVerdict.TOO_SMALL)]
    [InlineData("2", 35.8, GateVerdict.OCCUPIED)]
    [InlineData("Z9", 35.8, GateVerdict.NOT_FOUND)]
    [InlineData("6", 35.8, GateVerdict.NOT_FOUND)]
    public void RequestedGateIsJudged(string gate, double span, GateVerdict verdict) =>
        Assert.Equal(verdict, GateAllocator.Validate(Airport, gate, GateAllocator.RequiredRadius(span), [At(-50, -600)], Apron).Verdict);

    [Fact]
    public void ClockPositions()
    {
        Assert.Equal((12, 3, 6, 9, 12), (Geo.ClockPosition(5), Geo.ClockPosition(90), Geo.ClockPosition(180), Geo.ClockPosition(-90), Geo.ClockPosition(355)));
        Assert.Equal(60, Geo.DistanceNm(0, 0, 1, 0), 0);
        Assert.Equal(90, Geo.BearingTrue(0, 0, 0, 1), 1);
    }

    [Theory]
    [InlineData("ATCCOM.AC_MODEL_A20N.0.text", "A20N")]
    [InlineData("ATCCOM.AC_MODEL B737.0.tts", "B737")]
    [InlineData("$$:E195", "E195")]
    [InlineData("CRJX", "CRJX")]
    [InlineData("", null)]
    public void AircraftTypeFromModel(string model, string? type) => Assert.Equal(type, TrafficAircraft.TypeFromModel(model));

    [Fact]
    public void TrafficLabelsAvoidDuplicateFlightNumbers()
    {
        Assert.Equal("Pollot 408 (E195)", new TrafficAircraft { Airline = "Pollot", FlightNumber = "408", Model = "$$:E195" }.Label);
        Assert.Equal("WMT1446 (A321)", new TrafficAircraft { AtcId = "WMT1446", FlightNumber = "1446", Model = "A321" }.Label);
        Assert.Equal("408 (A320)", new TrafficAircraft { FlightNumber = "408", Model = "A320" }.Label);
        Assert.Equal("Lufthansa A320", new TrafficAircraft { Airline = "Lufthansa", Model = "A320" }.Label);
    }

    [Fact]
    public void DetectsCurrentStandWhenParkedOnOne()
    {
        Assert.Equal("2", GateAllocator.StandAt(Airport, new(-52, -598))?.Name);
        Assert.Equal("C5", GateAllocator.StandAt(Airport, new(310, -605))?.Name);
        Assert.Null(GateAllocator.StandAt(Airport, new(400, -600))); // Vehicle stand is ignored.
        Assert.Null(GateAllocator.StandAt(Airport, new(0, 0))); // On the runway, not a stand.
    }
}
