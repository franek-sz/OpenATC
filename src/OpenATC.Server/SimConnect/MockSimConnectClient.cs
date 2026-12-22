using OpenATC.Server.Navigation;
using OpenATC.Server.Services;

namespace OpenATC.Server.SimConnect;

/// <summary>Partial cockpit update for mock mode. Omitted fields keep their value.</summary>
public sealed record MockPatch(
    double? Com1 = null,
    double? Com2 = null,
    bool? Com1Transmit = null,
    bool? Com2Transmit = null,
    string? StationIdent = null,
    string? StationType = null,
    string? Squawk = null,
    bool? OnGround = null,
    double? AltitudeFt = null,
    double? AltitudeAglFt = null,
    double? AirspeedKt = null,
    double? GroundSpeedKt = null,
    double? VerticalSpeedFpm = null,
    double? HeadingDeg = null,
    double? Latitude = null,
    double? Longitude = null);

/// <summary>Stands in for the simulator: an airliner parked at Warsaw (EPWA), changed through <see cref="Patch"/>.</summary>
public sealed class MockSimConnectClient(TimeProvider time) : ISimConnectClient
{
    private readonly Lock _lock = new();
    private AircraftTelemetry _telemetry = new()
    {
        ReceivedAt = time.GetUtcNow(),
        // Stand 1 of the mock airport.
        Latitude = 52.1604,
        Longitude = 20.96574,
        IndicatedAltitudeFt = 362,
        AltitudeMslFt = 362,
        HeadingMagneticDeg = 354,
        MagneticVariationDeg = 6,
        OnGround = true,
        Com1 = new ComRadio(121_605, 121_905, Transmit: true, Receive: true, "EPWA", "CLR"),
        Com2 = new ComRadio(121_500, 122_800, Transmit: false, Receive: false),
        Squawk = "2000",
        TransponderState = 1,
        WindSpeedKt = 8,
        WindDirectionTrueDeg = 280,
        SeaLevelPressureHpa = 1016,
        TemperatureC = 4,
        WingspanM = 35.8,
        Title = "Mock A320neo",
        Model = "A20N",
        AtcId = "SP-MCK",
        AtcAirline = "LOT",
        AtcFlightNumber = "123",
    };

    public SimStatus Status => new(true, "Mock", "Mock aircraft; no simulator is involved");

    public AircraftTelemetry? Telemetry
    {
        get { lock (_lock) return _telemetry with { ReceivedAt = time.GetUtcNow() }; }
    }

    public IReadOnlyList<TrafficAircraft> Traffic { get; set; } = [];
    public IReadOnlyList<NearbyAirport> NearbyAirports => [new("EPWA", MockAirport.Latitude, MockAirport.Longitude)];

    /// <summary>Only the mock's own airport exists.</summary>
    public Task<AirportLayout?> RequestAirportAsync(string icao, CancellationToken cancellationToken) =>
        Task.FromResult(icao == "EPWA" ? MockAirport.Create(icao) : null);

    public AircraftTelemetry Patch(MockPatch patch)
    {
        lock (_lock)
        {
            var t = _telemetry;
            return _telemetry = t with
            {
                ReceivedAt = time.GetUtcNow(),
                Com1 = Tune(t.Com1, patch.Com1, patch.Com1Transmit, patch),
                Com2 = Tune(t.Com2, patch.Com2, patch.Com2Transmit, patch),
                Squawk = patch.Squawk ?? t.Squawk,
                OnGround = patch.OnGround ?? t.OnGround,
                IndicatedAltitudeFt = patch.AltitudeFt ?? t.IndicatedAltitudeFt,
                AltitudeMslFt = patch.AltitudeFt ?? t.AltitudeMslFt,
                AltitudeAglFt = patch.AltitudeAglFt ?? t.AltitudeAglFt,
                IndicatedAirspeedKt = patch.AirspeedKt ?? t.IndicatedAirspeedKt,
                GroundSpeedKt = patch.GroundSpeedKt ?? t.GroundSpeedKt,
                VerticalSpeedFpm = patch.VerticalSpeedFpm ?? t.VerticalSpeedFpm,
                HeadingMagneticDeg = patch.HeadingDeg ?? t.HeadingMagneticDeg,
                Latitude = patch.Latitude ?? t.Latitude,
                Longitude = patch.Longitude ?? t.Longitude,
            };
        }
    }

    private static ComRadio Tune(ComRadio radio, double? mhz, bool? transmit, MockPatch patch)
    {
        radio = radio with { Transmit = transmit ?? radio.Transmit };
        // A new frequency drops the old station's identity unless the patch supplies one.
        return mhz is null ? radio : radio with
        {
            StandbyKhz = radio.ActiveKhz,
            ActiveKhz = RadioFrequency.ToKhz(mhz.Value),
            StationIdent = patch.StationIdent ?? "",
            StationType = patch.StationType ?? "",
        };
    }
}
