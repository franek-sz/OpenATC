using OpenATC.Server.Services;

namespace OpenATC.Tests;

public class FrequencyAndRegionTests
{
    [Theory]
    [InlineData(118.7, 118_700)]
    [InlineData(118.305, 118_305)]
    [InlineData(118.02, 118_025)]
    [InlineData(121.97, 121_975)]
    [InlineData(136.99, 136_990)]
    public void DialableChannels(double mhz, int khz)
    {
        Assert.True(RadioFrequency.TryParseChannel(mhz, out var parsed));
        Assert.Equal(khz, parsed);
    }

    [Theory]
    [InlineData(118.045)]
    [InlineData(118.703)]
    [InlineData(117.95)]
    [InlineData(137.0)]
    [InlineData(118700)]
    [InlineData(double.NaN)]
    public void UndialableChannels(double mhz) => Assert.False(RadioFrequency.TryParseChannel(mhz, out _));

    [Theory]
    [InlineData("KJFK", PhraseologyStyle.FAA)]
    [InlineData("PHNL", PhraseologyStyle.FAA)]
    [InlineData("TJSJ", PhraseologyStyle.FAA)]
    [InlineData("CYYZ", PhraseologyStyle.ICAO_CA)]
    [InlineData("EPWA", PhraseologyStyle.ICAO)]
    [InlineData("TNCM", PhraseologyStyle.ICAO)]
    public void AirportDecidesPhraseology(string icao, PhraseologyStyle style) =>
        Assert.Equal(style, Region.FromAirport(icao));

    [Fact]
    public void RegionFollowsTheFlight()
    {
        var state = new AtcState { Origin = "EPWA", Destination = "KJFK", Phase = FlightPhase.ENROUTE };
        Assert.Equal("EPWA", Region.RelevantAirport(state, null));
        Assert.Equal("KJFK", Region.RelevantAirport(state with { Phase = FlightPhase.DESCENT }, null));
        Assert.Equal("EDDF", Region.RelevantAirport(new AtcState(), "EDDF"));
        Assert.Null(Region.RelevantAirport(new AtcState(), "Tower"));
    }
}
