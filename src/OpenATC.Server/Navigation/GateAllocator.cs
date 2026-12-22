using System.Text.RegularExpressions;
using OpenATC.Server.SimConnect;

namespace OpenATC.Server.Navigation;

public enum GateVerdict { AVAILABLE, OCCUPIED, TOO_SMALL, NOT_FOUND }

/// <param name="TightFit">Slightly under the aircraft's size; used only when nothing larger is free or the pilot asks for it.</param>
public sealed record GateOption(Stand Stand, bool TightFit, double DistanceM);

public sealed record GateRequest(GateVerdict Verdict, GateOption? Option, TrafficAircraft? OccupiedBy);

/// <summary>Finds stands the aircraft physically fits, given its real wingspan and what is parked around them.</summary>
public static partial class GateAllocator
{
    private const double PositionToleranceM = 3;

    /// <summary>Half the wingspan, rounded up: 18 m for an A320, 33 m for an A350, 40 m for an A380.</summary>
    public static double RequiredRadius(double wingspanM) => Math.Ceiling(wingspanM / 2);

    /// <summary>
    /// Sceneries often draw stands a little under size: Warsaw's A320 gates are 15 m and JFK's A380 gates 36 m.
    /// </summary>
    private static double TightRadius(double required) => required - Math.Max(3, required * 0.1);

    public static IReadOnlyList<GateOption> Find(AirportLayout airport, double requiredRadiusM, IEnumerable<TrafficAircraft> traffic, LocalPoint from)
    {
        var parked = Parked(airport, traffic);
        var fits = airport.Stands
            .Where(s => IsAirlinerStand(s.Type) && s.RadiusM >= TightRadius(requiredRadiusM))
            .Where(s => Blocker(s, requiredRadiusM, parked) is null)
            .Select(s => new GateOption(s, s.RadiusM < requiredRadiusM, s.Position.DistanceTo(from)))
            .ToList();
        // Smallest stand that fits first, so an A320 leaves the heavy stands free; then gates over ramps; then nearest.
        return [.. fits.OrderBy(o => o.TightFit)
            .ThenBy(o => (o.TightFit ? -1 : 1) * o.Stand.RadiusM * 25 + (IsGate(o.Stand.Type) ? 0 : 150) + o.DistanceM / 10)];
    }

    public static Stand? StandAt(AirportLayout airport, LocalPoint position) => airport.Stands
        .Where(s => s.Type != StandType.Vehicle && s.Name.Length > 0)
        .Select(s => (Stand: s, Distance: s.Position.DistanceTo(position)))
        .Where(x => x.Distance <= Math.Max(15, x.Stand.RadiusM))
        .OrderBy(x => x.Distance)
        .Select(x => x.Stand)
        .FirstOrDefault();

    public static GateRequest Validate(AirportLayout airport, string requested, double requiredRadiusM, IEnumerable<TrafficAircraft> traffic, LocalPoint from)
    {
        var key = Key(requested);
        var matches = airport.Stands.Where(s => s.Type != StandType.Vehicle && Key(s.Name) == key).OrderByDescending(s => s.RadiusM).ToList();
        if (matches.Count == 0) return new(GateVerdict.NOT_FOUND, null, null);

        var parked = Parked(airport, traffic);
        TrafficAircraft? occupant = null;
        foreach (var stand in matches.Where(s => s.RadiusM >= TightRadius(requiredRadiusM)))
        {
            if (Blocker(stand, requiredRadiusM, parked) is not { } blocker)
                return new(GateVerdict.AVAILABLE, new(stand, stand.RadiusM < requiredRadiusM, stand.Position.DistanceTo(from)), null);
            occupant ??= blocker;
        }
        return occupant is null ? new(GateVerdict.TOO_SMALL, null, null) : new(GateVerdict.OCCUPIED, null, occupant);
    }

    private static List<(TrafficAircraft Aircraft, LocalPoint Position)> Parked(AirportLayout airport, IEnumerable<TrafficAircraft> traffic) =>
        [.. traffic.Where(t => t.OnGround).Select(t => (t, airport.ToLocal(t.Latitude, t.Longitude)))];

    /// <summary>The aircraft whose wings would touch ours if we parked here.</summary>
    private static TrafficAircraft? Blocker(Stand stand, double requiredRadiusM, List<(TrafficAircraft Aircraft, LocalPoint Position)> parked)
    {
        foreach (var (aircraft, position) in parked)
        {
            var otherHalfSpan = aircraft.WingspanM > 0 ? aircraft.WingspanM / 2 : 17;
            var ours = Math.Min(requiredRadiusM, stand.RadiusM);
            if (stand.Position.DistanceTo(position) < ours + otherHalfSpan - PositionToleranceM) return aircraft;
        }
        return null;
    }

    private static bool IsGate(StandType type) =>
        type is StandType.GateSmall or StandType.GateMedium or StandType.GateHeavy or StandType.GateExtra;

    private static bool IsAirlinerStand(StandType type) => IsGate(type) ||
        type is StandType.RampGa or StandType.RampGaMedium or StandType.RampGaLarge or StandType.RampGaExtra;

    private static string Key(string name) =>
        LeadingZeros().Replace(Noise().Replace(name.ToUpperInvariant(), ""), "$1");

    [GeneratedRegex(@"GATE|STAND|RAMP|PARKING|[\s\-]")]
    private static partial Regex Noise();

    [GeneratedRegex(@"^([A-Z]*)0+(?=\d)")]
    private static partial Regex LeadingZeros();
}
