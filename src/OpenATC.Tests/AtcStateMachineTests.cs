using OpenATC.Server.Services;

namespace OpenATC.Tests;

public class AtcStateMachineTests
{
    private readonly FakeSim _sim = new();
    private readonly AtcStateMachine _atc;

    public AtcStateMachineTests() => _atc = _sim.StateMachine();

    private void ContactDelivery() => Assert.True(_atc.Apply(new() { Controller = "Warsaw Delivery" }).Applied);

    private UpdateResult HandOff(string to, double mhz) =>
        _atc.Apply(new() { HandoffController = to, HandoffFrequencyMhz = mhz });

    [Fact]
    public void FirstContactBindsTheTunedFrequency()
    {
        Assert.False(_atc.Apply(new() { Callsign = "LOT 123" }).Applied);

        ContactDelivery();
        Assert.Equal(new ControllerStation("Warsaw Delivery", 121_600), _atc.Snapshot().State.Controller);

        _sim.TuneCom1(122_800);
        Assert.Equal(RadioStatus.NO_RESPONSE, _atc.Snapshot().Gate.Status);
    }

    [Fact]
    public void HandoffMovesThePilotToTheNewFrequency()
    {
        ContactDelivery();
        Assert.True(HandOff("Warsaw Ground", 121.9).Applied);
        Assert.Equal(RadioStatus.WRONG_PREVIOUS, _atc.Snapshot().Gate.Status);

        _sim.TuneCom1(121_900);
        Assert.Equal(RadioStatus.OK, _atc.Snapshot().Gate.Status);
    }

    [Fact]
    public void NothingChangesWhileThePilotIsUnheard()
    {
        ContactDelivery();
        var before = _atc.Snapshot().State;

        _sim.TuneCom1(122_800);
        Assert.False(_atc.Apply(new() { Runway = "29" }).Applied);
        Assert.False(HandOff("Warsaw Tower", 122.8).Applied);

        _sim.Telemetry = null;
        Assert.False(_atc.Apply(new() { Runway = "29" }).Applied);
        Assert.Equal(before, _atc.Snapshot().State);
    }

    [Fact]
    public void PreviousControllerMayOnlyCorrectTheHandoff()
    {
        ContactDelivery();
        HandOff("Warsaw Ground", 121.9);

        Assert.False(_atc.Apply(new() { Runway = "29" }).Applied);
        Assert.False(_atc.Apply(new() { Runway = "29", HandoffController = "Warsaw Ground", HandoffFrequencyMhz = 121.905 }).Applied);

        Assert.True(HandOff("Warsaw Ground", 121.955).Applied);
        var state = _atc.Snapshot().State;
        Assert.Equal(("Warsaw Delivery", 121_955), (state.PreviousController!.Name, state.Controller!.Khz));
    }

    [Fact]
    public void ActiveControllerCannotBeSwappedWithoutAHandoff()
    {
        ContactDelivery();
        Assert.False(_atc.Apply(new() { Controller = "Warsaw Tower" }).Applied);
        Assert.False(_atc.Apply(new() { HandoffController = "Warsaw Tower" }).Applied);
        Assert.False(HandOff("Warsaw Tower", 118.045).Applied);
        Assert.Equal("Warsaw Delivery", _atc.Snapshot().State.Controller!.Name);
    }

    [Fact]
    public void ClearanceIsStoredNormalizedAndBlanksAreIgnored()
    {
        ContactDelivery();
        var result = _atc.Apply(new()
        {
            Runway = "rwy 5l", Destination = "eddf", ClearedAltitudeFt = 6000, Squawk = "0341", Gate = " ",
            HandoffController = "", HandoffFrequencyMhz = 0,
        });

        Assert.True(result.Applied);
        Assert.Equal(("05L", "EDDF", 6000, "0341"),
            (result.State.Runway, result.State.Destination, result.State.ClearedAltitudeFt, result.State.Squawk));
        Assert.Null(result.State.Gate);
        Assert.Null(result.State.PreviousController);
    }

    [Theory]
    [InlineData("37", null, null, null)]
    [InlineData(null, "2389", null, null)]
    [InlineData(null, null, 350, null)]
    [InlineData(null, null, null, "Warsaw")]
    public void OneInvalidFieldRejectsTheWholeUpdate(string? runway, string? squawk, int? altitude, string? origin)
    {
        ContactDelivery();
        var result = _atc.Apply(new()
        {
            Callsign = "LOT 123", Runway = runway, Squawk = squawk, ClearedAltitudeFt = altitude, Origin = origin,
        });
        Assert.False(result.Applied);
        Assert.Single(result.Errors);
        Assert.Null(_atc.Snapshot().State.Callsign);
    }

    [Fact]
    public void ImplausiblePhaseIsAppliedWithAWarning()
    {
        ContactDelivery();
        var result = _atc.Apply(new() { Phase = FlightPhase.ENROUTE });
        Assert.True(result.Applied);
        Assert.Single(result.Warnings);
        Assert.Empty(_atc.Apply(new() { Phase = FlightPhase.TAXI_OUT }).Warnings);
    }

    [Fact]
    public async Task KnownAirportRejectsWrongFrequenciesAndRunways()
    {
        _sim.NearbyAirports = [new("EPWA", 0, 0)];
        await _sim.Airports.GetAsync("EPWA", default);
        ContactDelivery();

        Assert.Contains("121.905", HandOff("Warsaw Ground", 121.8).Errors.Single());
        // Airline ramp control does not count as Ground.
        Assert.False(HandOff("Warsaw Ground", 131.375).Applied);
        Assert.Contains("11/29", _atc.Apply(new() { Runway = "05L" }).Errors.Single());
        Assert.True(_atc.Apply(new() { Runway = "29", HandoffController = "Warsaw Ground", HandoffFrequencyMhz = 121.905 }).Applied);
    }

    [Fact]
    public void FlightPlanFillsTheStateOnAnyFrequency()
    {
        _sim.Telemetry = null;
        _atc.LoadPlan(new() { Origin = "EPWA", Destination = "EDDF", Callsign = "LOT381", CruiseAltitudeFt = 36_000 });
        var snapshot = _atc.Snapshot();
        Assert.Equal(("EPWA", "EDDF", "LOT381", 36_000), (snapshot.State.Origin, snapshot.State.Destination, snapshot.State.Callsign, snapshot.State.CruiseAltitudeFt));
        _atc.Reset();
        Assert.Null(_atc.Snapshot().Plan);
    }
}
