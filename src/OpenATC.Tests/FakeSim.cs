using Microsoft.Extensions.Logging.Abstractions;
using OpenATC.Server;
using OpenATC.Server.Navigation;
using OpenATC.Server.Services;
using OpenATC.Server.SimConnect;

namespace OpenATC.Tests;

internal sealed class FakeSim : ISimConnectClient
{
    public SimStatus Status => new(Telemetry is not null, "Test", "");
    public AircraftTelemetry? Telemetry { get; set; } = Aircraft(121_600);

    public IReadOnlyList<TrafficAircraft> Traffic { get; set; } = [];
    public IReadOnlyList<NearbyAirport> NearbyAirports { get; set; } = [];
    public Task<AirportLayout?> RequestAirportAsync(string icao, CancellationToken cancellationToken) =>
        Task.FromResult(icao == "EPWA" ? MockAirport.Create(icao) : null);

    public void TuneCom1(int khz) => Telemetry = Telemetry! with { Com1 = Telemetry.Com1 with { ActiveKhz = khz } };

    public static AircraftTelemetry Aircraft(int com1Khz, bool com1Transmit = true, int com2Khz = 122_800, bool com2Transmit = false) => new()
    {
        ReceivedAt = DateTimeOffset.UnixEpoch,
        OnGround = true,
        Com1 = new ComRadio(com1Khz, 0, com1Transmit, true),
        Com2 = new ComRadio(com2Khz, 0, com2Transmit, false),
    };

    public AirportDirectory Airports { get; }
    public FakeSim() => Airports = new(this);

    public AtcStateMachine StateMachine() => new(this, Airports, new OpenAtcOptions(), NullLogger<AtcStateMachine>.Instance);
}
