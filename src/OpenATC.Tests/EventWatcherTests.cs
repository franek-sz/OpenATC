using OpenATC.Server;
using OpenATC.Server.Navigation;
using OpenATC.Server.Services;
using OpenATC.Server.SimConnect;

namespace OpenATC.Tests;

public class EventWatcherTests
{
    private static readonly AirportLayout Airport = MockAirport.Create("EPWA");
    private readonly EnrouteCenters _centers = new([new("West Control", 130.0, 52, 15), new("East Control", 131.0, 52, 25)]);
    private readonly EventWatcher _watcher;
    private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

    public EventWatcherTests() => _watcher = new(_centers, new OpenAtcOptions());

    private static AtcState State(string controller, FlightPhase phase) => new()
    {
        Controller = new(controller, 121_905), PreviousController = new("Mock Delivery", 121_605), Phase = phase,
        Origin = "EPWA", Destination = "EPWA", Runway = "11",
    };

    private static AircraftTelemetry Pilot(double x, double y, double agl = 0, double vs = 0, double speed = 0)
    {
        var p = NavigationTests.At(x, y);
        return FakeSim.Aircraft(121_905) with
        {
            Latitude = p.Latitude, Longitude = p.Longitude, HeadingMagneticDeg = 90, OnGround = agl == 0,
            IndicatedAltitudeFt = 362 + agl, AltitudeMslFt = 362 + agl, AltitudeAglFt = agl, VerticalSpeedFpm = vs, GroundSpeedKt = speed,
        };
    }

    private AtcEvent? Tick(AtcState state, AircraftTelemetry? pilot, double seconds = 20, FlightPlan? plan = null, params TrafficAircraft[] traffic)
    {
        _now += TimeSpan.FromSeconds(seconds);
        return _watcher.Evaluate(new(new(state, FrequencyGate.Evaluate(pilot, state, 5), pilot, plan), Airport, state.Destination is null ? null : Airport, traffic, _now));
    }

    private const double Nm = 1852;

    [Fact]
    public void HoldingShortHandsOffToTower()
    {
        var state = State("Mock Ground", FlightPhase.TAXI_OUT);
        Assert.Null(Tick(state, Pilot(-1450, -190, speed: 12)));
        Assert.Null(Tick(state, Pilot(-100, -600)));
        var e = Tick(state, Pilot(-1450, -100));
        Assert.Equal("Holding short", e?.Label);
        Assert.Contains("118.305", e!.Facts);
    }

    [Fact]
    public void TowerSpeaksAgainWhenTheRunwayClears()
    {
        var state = State("Mock Tower", FlightPhase.HOLD_SHORT);
        var final = NavigationTests.At(-1500 - 2 * Nm, 0, false, 90, 650, -700);
        Assert.Contains("hold short", Tick(state, Pilot(-1450, -100), traffic: final)?.Action);
        Assert.Null(Tick(state, Pilot(-1450, -100), traffic: final));
        Assert.Contains("take-off clearance", Tick(state, Pilot(-1450, -100))?.Action);
        Assert.Null(Tick(state with { LastClearance = "Runway 11 cleared for take-off" }, Pilot(-1450, -100), 500));
    }

    [Fact]
    public void LinedUpAircraftGetsItsTakeOffClearance()
    {
        var state = State("Mock Tower", FlightPhase.HOLD_SHORT) with { LastClearance = "Runway 11, line up and wait" };
        Assert.Null(Tick(state, Pilot(-1400, 0), traffic: NavigationTests.At(500, 0)));
        Assert.Equal("Ready on the runway", Tick(state, Pilot(-1400, 0))?.Label);
    }

    [Fact]
    public void AirborneHandsOffToDeparture()
    {
        var state = State("Mock Tower", FlightPhase.TAKEOFF);
        Assert.Null(Tick(state, Pilot(3000, 0, 800, 2000)));
        // This airport lists no departure frequency, so approach works it.
        Assert.Contains("125.055", Tick(state, Pilot(4000, 0, 1500, 2000))?.Facts);
    }

    [Fact]
    public void EventsRepeatOnceAfterACooldown()
    {
        var state = State("Mock Tower", FlightPhase.TAKEOFF);
        var pilot = Pilot(4000, 0, 1500, 2000);
        Assert.NotNull(Tick(state, pilot));
        Assert.Null(Tick(state, pilot, 60));
        Assert.NotNull(Tick(state, pilot, 100));
        Assert.Null(Tick(state, pilot, 1000));
    }

    [Fact]
    public void ClimbsInStepsUpToCruise()
    {
        var state = State("Mock Departure", FlightPhase.DEPARTURE) with { ClearedAltitudeFt = 6000, CruiseAltitudeFt = 36_000 };
        Assert.Null(Tick(state, Pilot(20 * Nm, 0, 3000, 2000)));
        Assert.Equal("Approaching cleared level", Tick(state, Pilot(20 * Nm, 0, 4700, 2000))?.Label);
        Assert.Equal("Approaching cleared level", Tick(state with { ClearedAltitudeFt = 11_000 }, Pilot(25 * Nm, 0, 10_000, 2000))?.Label);
        Assert.Contains("East Control", Tick(state with { ClearedAltitudeFt = 24_000 }, Pilot(60 * Nm, 0, 13_000, 2000))?.Facts);
        Assert.Null(Tick(state with { Controller = new("East Control", 121_905), Phase = FlightPhase.ENROUTE, ClearedAltitudeFt = 36_000 }, Pilot(300 * Nm, 0, 35_000)));
    }

    [Fact]
    public void CenterBoundaryNeedsAClearMargin()
    {
        var state = State("West Control", FlightPhase.ENROUTE) with { Destination = null };
        AtcEvent? At(double lon) => Tick(state, Pilot(0, 0, 35_000) with { Latitude = 52, Longitude = lon });
        Assert.Null(At(20.2));
        Assert.Equal("Center boundary", At(21)?.Label);
        Assert.Null(_centers.Next("Unlisted Radar", 52, 24));
    }

    [Fact]
    public void DescentStartsNearTheTopOfDescent()
    {
        var state = State("East Control", FlightPhase.ENROUTE) with { ClearedAltitudeFt = 35_000, CruiseAltitudeFt = 35_000 };
        Assert.Null(Tick(state, Pilot(200 * Nm, 0, 35_000)));
        Assert.Equal("Top of descent", Tick(state, Pilot(120 * Nm, 0, 35_000))?.Label);

        var far = Pilot(220 * Nm, 0, 35_000);
        var plan = new FlightPlan { Origin = "EPWA", Destination = "EPWA", Star = "SORIX 3U", TopOfDescent = new("TOD", far.Latitude, far.Longitude) };
        _now += TimeSpan.FromHours(1);
        Assert.Contains("SORIX 3U", Tick(state, far, plan: plan)?.Facts);
    }

    [Fact]
    public void ArrivalSequence()
    {
        var center = State("East Control", FlightPhase.DESCENT) with { ClearedAltitudeFt = 9000 };
        Assert.Contains("125.055", Tick(center, Pilot(-38 * Nm, 0, 14_000, -1500))?.Facts);

        var approach = center with { Controller = new("Mock Approach", 121_905), Phase = FlightPhase.APPROACH };
        Assert.Equal("Approaching cleared level", Tick(approach, Pilot(-30 * Nm, 0, 9000, -1000))?.Label);
        Assert.Equal("Approach clearance due", Tick(approach, Pilot(-20 * Nm, 0, 5000, -500))?.Label);
        Assert.Contains("118.305", Tick(approach with { LastClearance = "Cleared ILS approach runway 11" }, Pilot(-11 * Nm, 0, 3000, -700))?.Facts);

        var tower = approach with { Controller = new("Mock Tower", 121_905), Phase = FlightPhase.FINAL };
        Assert.Contains("continue", Tick(tower, Pilot(-5 * Nm, 0, 1500, -700), traffic: NavigationTests.At(500, 0))?.Action);
        Assert.Contains("landing clearance", Tick(tower, Pilot(-3 * Nm, 0, 900, -700))?.Action);

        var landed = tower with { LastClearance = "Runway 11 cleared to land" };
        Assert.Null(Tick(landed, Pilot(800, 0, speed: 25)));
        Assert.Equal("Runway vacated", Tick(landed, Pilot(1450, -90, speed: 15))?.Label);
    }

    [Fact]
    public void TrafficIsCalledOncePerMinutePerAircraft()
    {
        var state = State("Mock Departure", FlightPhase.DEPARTURE);
        var pilot = Pilot(0, 0, 5000);
        var other = NavigationTests.At(2 * Nm, 0, false, 270, 5500);
        Assert.Contains("12 o'clock", Tick(state, pilot, traffic: other)?.Facts);
        Assert.Null(Tick(state, pilot, 30, null, other));
        Assert.NotNull(Tick(state, pilot, 31, null, other));
        Assert.Null(Tick(state, pilot, 100, null, NavigationTests.At(2 * Nm, 0, false, 270, 7000)));
    }

    [Fact]
    public void SilenceUnlessThePilotIsListening()
    {
        var state = State("Mock Tower", FlightPhase.TAKEOFF);
        var pilot = Pilot(4000, 0, 1500, 2000);
        Assert.Null(Tick(state, pilot with { Com1 = pilot.Com1 with { ActiveKhz = 122_800 } }, 500));
        Assert.Null(Tick(state, null, 500));
        Assert.Null(Tick(new AtcState(), pilot, 500));
    }

    [Fact]
    public void MissedHandoffIsMentionedOnce()
    {
        var state = State("Mock Ground", FlightPhase.CLEARANCE);
        var onOldFrequency = Pilot(-100, -600) with { Com1 = new(121_605, 0, true, true) };
        Assert.Null(Tick(state, onOldFrequency));
        Assert.Null(Tick(state, onOldFrequency, 100));
        Assert.Contains("Mock Delivery", Tick(state, onOldFrequency, 30)?.Action);
        Assert.Null(Tick(state, onOldFrequency, 1000));
    }
}
