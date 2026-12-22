using OpenATC.Server.Services;
using OpenATC.Server.SimConnect;

namespace OpenATC.Tests;

public class FrequencyGateTests
{
    private static readonly AtcState HandedToTower = new()
    {
        PreviousController = new("Warsaw Ground", 121_900),
        Controller = new("Warsaw Tower", 118_305),
    };

    private static RadioStatus Status(AircraftTelemetry? t, AtcState state) => FrequencyGate.Evaluate(t, state, 5).Status;

    [Theory]
    [InlineData(118_305, RadioStatus.OK)]
    [InlineData(118_300, RadioStatus.OK)]
    [InlineData(118_310, RadioStatus.OK)]
    [InlineData(118_315, RadioStatus.NO_RESPONSE)]
    [InlineData(121_900, RadioStatus.WRONG_PREVIOUS)]
    [InlineData(122_800, RadioStatus.NO_RESPONSE)]
    [InlineData(0, RadioStatus.NO_RESPONSE)]
    public void Com1DecidesWhoHears(int khz, RadioStatus expected) =>
        Assert.Equal(expected, Status(FakeSim.Aircraft(khz), HandedToTower));

    [Fact]
    public void OnlyTheTransmittingRadioCounts()
    {
        var towerOnUnselectedCom2 = FakeSim.Aircraft(122_800, com2Khz: 118_305);
        Assert.Equal(RadioStatus.NO_RESPONSE, Status(towerOnUnselectedCom2, HandedToTower));

        var transmittingOnCom2 = FakeSim.Aircraft(122_800, com1Transmit: false, com2Khz: 118_305, com2Transmit: true);
        var gate = FrequencyGate.Evaluate(transmittingOnCom2, HandedToTower, 5);
        Assert.Equal((RadioStatus.OK, "COM2"), (gate.Status, gate.RadioName));
    }

    [Fact]
    public void ActiveControllerWinsWhenBothRadiosTransmit() =>
        Assert.Equal(RadioStatus.OK, Status(FakeSim.Aircraft(121_900, true, 118_305, true), HandedToTower));

    [Fact]
    public void FallsBackToCom1WhenNoRadioReportsTransmit() =>
        Assert.Equal(RadioStatus.OK, Status(FakeSim.Aircraft(118_305, com1Transmit: false), HandedToTower));

    [Fact]
    public void NoTelemetryMeansDisconnected() =>
        Assert.Equal(RadioStatus.SIM_DISCONNECTED, Status(null, HandedToTower));

    [Fact]
    public void FirstContactIsAnsweredExceptOnAnAtis()
    {
        var gate = FrequencyGate.Evaluate(FakeSim.Aircraft(121_600), new AtcState(), 5);
        Assert.True(gate is { Status: RadioStatus.OK, InitialContact: true });

        var atis = FakeSim.Aircraft(120_455);
        atis = atis with { Com1 = atis.Com1 with { StationType = "ATIS" } };
        Assert.Equal(RadioStatus.NO_RESPONSE, Status(atis, new AtcState()));
    }
}
