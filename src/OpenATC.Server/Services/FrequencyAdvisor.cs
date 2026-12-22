using OpenATC.Server.Navigation;

namespace OpenATC.Server.Services;

/// <summary>Knows which frequencies a controller position really uses in the loaded scenery.</summary>
public static class FrequencyAdvisor
{
    public static IReadOnlyList<AirportFrequency> For(AirportLayout airport, ControllerRole role)
    {
        FrequencyType[] types = role switch
        {
            ControllerRole.Delivery => [FrequencyType.Clearance, FrequencyType.ClearancePreTaxi, FrequencyType.RemoteClearance],
            ControllerRole.Ground => [FrequencyType.Ground],
            ControllerRole.Tower => [FrequencyType.Tower],
            ControllerRole.Departure => [FrequencyType.Departure],
            ControllerRole.Approach => [FrequencyType.Approach],
            _ => [],
        };
        var found = airport.Frequencies
            .Where(f => types.Contains(f.Type) && RadioFrequency.TryParseChannel(f.Khz / 1000.0, out _))
            // Airline ramp control is listed as ground but does not issue ATC clearances.
            .Where(f => !f.Name.Contains("RAMP", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(f => f.Khz)
            .ToList();
        // Outside the US, approach usually works departures as well.
        return found.Count == 0 && role == ControllerRole.Departure ? For(airport, ControllerRole.Approach) : found;
    }

    /// <summary>An error naming the right frequencies, or null when the handoff is fine or cannot be judged.</summary>
    public static string? CheckHandoff(string controller, int khz, AirportLayout? relevant, IEnumerable<AirportLayout> others, int toleranceKhz)
    {
        var role = ControllerStation.RoleOf(controller);
        if (relevant is null || For(relevant, role) is not { Count: > 0 } expected) return null;
        if (others.Append(relevant).Any(a => For(a, role).Any(f => Math.Abs(f.Khz - khz) <= toleranceKhz))) return null;
        return $"{RadioFrequency.Format(khz)} is not a {role} frequency at {relevant.Icao}. Use {string.Join(" or ", expected.Take(3).Select(f => RadioFrequency.Format(f.Khz)))}.";
    }
}
