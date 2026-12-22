using System.Text.Json;
using OpenATC.Server.Navigation;

namespace OpenATC.Server.Services;

public sealed record EnrouteCenter(string Name, double Frequency, double Lat, double Lon);

/// <summary>Enroute control positions. The nearest one is taken to be responsible, which approximates real boundaries.</summary>
public sealed class EnrouteCenters(IReadOnlyList<EnrouteCenter> centers)
{
    /// <summary>How much closer another center must be before it takes over, so a flight along a boundary is not bounced.</summary>
    private const double HandoffMarginNm = 25;

    public static EnrouteCenters Load() => new(JsonSerializer.Deserialize<List<EnrouteCenter>>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "enroute-centers.json")), JsonSerializerOptions.Web)!);

    public EnrouteCenter? Nearest(double latitude, double longitude) => centers.MinBy(c => Distance(c, latitude, longitude));

    /// <summary>The center to hand off to, or null to stay with the current one.</summary>
    public EnrouteCenter? Next(string currentController, double latitude, double longitude)
    {
        var nearest = Nearest(latitude, longitude);
        var current = centers.FirstOrDefault(c => c.Name.Equals(currentController, StringComparison.OrdinalIgnoreCase));
        if (nearest is null || nearest == current) return null;
        // A center the model named itself is not in the table, so there is no distance to compare; leave it be.
        return current is not null && Distance(current, latitude, longitude) - Distance(nearest, latitude, longitude) > HandoffMarginNm
            ? nearest : null;
    }

    private static double Distance(EnrouteCenter c, double latitude, double longitude) => Geo.DistanceNm(c.Lat, c.Lon, latitude, longitude);
}
