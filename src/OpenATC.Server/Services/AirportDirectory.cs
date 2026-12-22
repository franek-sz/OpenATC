using System.Collections.Concurrent;
using OpenATC.Server.Navigation;
using OpenATC.Server.SimConnect;

namespace OpenATC.Server.Services;

/// <summary>Airports read from the simulator, kept for the rest of the run.</summary>
public sealed class AirportDirectory(ISimConnectClient sim)
{
    private readonly ConcurrentDictionary<string, AirportLayout> _airports = new(StringComparer.OrdinalIgnoreCase);

    public AirportLayout? Cached(string? icao) => icao is null ? null : _airports.GetValueOrDefault(icao);

    public async Task<AirportLayout?> GetAsync(string? icao, CancellationToken cancellationToken)
    {
        if (!Region.IsIcaoCode(icao)) return null;
        if (_airports.TryGetValue(icao!, out var known)) return known;
        var layout = await sim.RequestAirportAsync(icao!.ToUpperInvariant(), cancellationToken);
        if (layout is not null) _airports[icao] = layout;
        return layout;
    }

    /// <summary>The closest airport with an ICAO code, or null when none is within 15 NM.</summary>
    public string? Nearest(AircraftTelemetry telemetry) => sim.NearbyAirports
        .Where(a => Region.IsIcaoCode(a.Icao))
        .Select(a => (a.Icao, Distance: Geo.DistanceNm(telemetry.Latitude, telemetry.Longitude, a.Latitude, a.Longitude)))
        .Where(a => a.Distance < 15)
        .OrderBy(a => a.Distance)
        .Select(a => a.Icao)
        .FirstOrDefault();
}
