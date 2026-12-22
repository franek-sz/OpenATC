using OpenATC.Server.Navigation;

namespace OpenATC.Server.SimConnect;

public sealed record SimStatus(bool Connected, string Mode, string Detail);

public sealed record NearbyAirport(string Icao, double Latitude, double Longitude);

public interface ISimConnectClient
{
    SimStatus Status { get; }

    /// <summary>Latest aircraft state, or null while no flight is available.</summary>
    AircraftTelemetry? Telemetry { get; }

    /// <summary>All other aircraft around the pilot, a few seconds old at most.</summary>
    IReadOnlyList<TrafficAircraft> Traffic { get; }

    IReadOnlyList<NearbyAirport> NearbyAirports { get; }

    /// <summary>Reads an airport from the loaded scenery. Null if it does not exist or the simulator does not answer.</summary>
    Task<AirportLayout?> RequestAirportAsync(string icao, CancellationToken cancellationToken);
}
