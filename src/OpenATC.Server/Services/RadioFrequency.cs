using System.Globalization;

namespace OpenATC.Server.Services;

/// <summary>COM frequencies are kept as whole kHz so comparisons never depend on floating point.</summary>
public static class RadioFrequency
{
    public static int ToKhz(double mhz) =>
        double.IsFinite(mhz) && mhz is > 0 and < 1000 ? (int)Math.Round(mhz * 1000) : 0;

    public static string Format(int khz) =>
        (khz / 1000m).ToString("000.000", CultureInfo.InvariantCulture);

    /// <summary>
    /// Accepts a frequency a pilot can actually dial: the civil airband on a 25 kHz or 8.33 kHz channel.
    /// The spoken short form of a 25 kHz channel (118.02, 121.97) is expanded to the full channel.
    /// </summary>
    public static bool TryParseChannel(double mhz, out int khz)
    {
        khz = ToKhz(mhz);
        if (khz % 100 is 20 or 70) khz += 5;
        return khz is >= 118_000 and <= 136_990 && khz % 25 is 0 or 5 or 10 or 15;
    }
}
