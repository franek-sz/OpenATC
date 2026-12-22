using System.Text;
using OpenATC.Server.SimConnect;

namespace OpenATC.Tests;

public class SimVarsTests
{
    private static byte[] Payload(params (string Name, object Value)[] values)
    {
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        foreach (var (name, value) in values)
        {
            writer.Write((uint)SimVars.All.ToList().FindIndex(v => v.Name == name));
            if (value is string text) writer.Write(Encoding.UTF8.GetBytes(text.PadRight(SimVars.TextLength, '\0')));
            else writer.Write(Convert.ToDouble(value));
        }
        return stream.ToArray();
    }

    [Fact]
    public void DecodesTaggedValues()
    {
        var t = SimVars.Decode(Payload(
            ("COM ACTIVE FREQUENCY:1", 118.30499267578125),
            ("COM TRANSMIT:1", 1),
            ("TRANSPONDER CODE:1", 0x0341),
            ("COM ACTIVE FREQ TYPE:1", "TWR"),
            ("TITLE", "A380X")), 5, DateTimeOffset.UnixEpoch);

        Assert.Equal((118_305, true, "TWR"), (t.Com1.ActiveKhz, t.Com1.Transmit, t.Com1.StationType));
        Assert.Equal(("0341", "A380X"), (t.Squawk, t.Title));
    }

    [Fact]
    public void AMissingVariableDoesNotShiftTheOthers()
    {
        var t = SimVars.Decode(Payload(("PLANE LATITUDE", 52.1), ("SEA LEVEL PRESSURE", 1016)), 2, DateTimeOffset.UnixEpoch);
        Assert.Equal((52.1, 0d, 1016d), (t.Latitude, t.Longitude, t.SeaLevelPressureHpa));
    }

    [Fact]
    public void PlaceholderStationIsDropped()
    {
        var t = SimVars.Decode(Payload(("COM ACTIVE FREQ IDENT:1", "COM"), ("COM ACTIVE FREQ TYPE:1", "ACTIVE")), 2, DateTimeOffset.UnixEpoch);
        Assert.Equal(("", ""), (t.Com1.StationIdent, t.Com1.StationType));
    }

    [Theory]
    [InlineData(-0.0, 90.00032, true)]
    [InlineData(0, 0, true)]
    [InlineData(52.1672, 20.9679, false)]
    [InlineData(-0.0226, 109.4, false)]
    public void MenuIsNotAFlight(double latitude, double longitude, bool menu)
    {
        var t = SimVars.Decode(Payload(("PLANE LATITUDE", latitude), ("PLANE LONGITUDE", longitude)), 2, DateTimeOffset.UnixEpoch);
        Assert.Equal(menu, t.IsMenuPlaceholder);
    }

    [Fact]
    public void TruncatedDataIsTolerated()
    {
        var data = Payload(("PLANE LATITUDE", 52.1), ("PLANE LONGITUDE", 20.9));
        Assert.Equal(52.1, SimVars.Decode(data.AsSpan(0, data.Length - 3), 2, DateTimeOffset.UnixEpoch).Latitude);
    }
}
