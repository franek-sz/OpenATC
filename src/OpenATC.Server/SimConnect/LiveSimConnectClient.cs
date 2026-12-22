using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using OpenATC.Server.Navigation;

namespace OpenATC.Server.SimConnect;

/// <summary>
/// Keeps a SimConnect session open on its own thread. The pilot's aircraft arrives once a second, other traffic every
/// few seconds, and airports on request.
/// </summary>
public sealed class LiveSimConnectClient(OpenAtcOptions options, TimeProvider time, ILogger<LiveSimConnectClient> logger)
    : BackgroundService, ISimConnectClient
{
    private const uint AircraftId = 1, TrafficId = 2, AirportDefinitionId = 3, AirportListId = 4, FirstAirportRequestId = 1000;
    private const uint TrafficRadiusM = 92_600; // 50 NM

    private const int RecvHeaderSize = 12;
    private const int SimObjectDataOffset = 40;
    private const int FacilityDataOffset = 40;
    private const int AirportListOffset = 28;
    private const int AirportListItemSize = 36;

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SilenceBeforeReconnect = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TrafficInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan AirportListInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AirportTimeout = TimeSpan.FromSeconds(10);

    private sealed record AirportRequest(string Icao, TaskCompletionSource<AirportLayout?> Result);

    private readonly ConcurrentQueue<AirportRequest> _airportRequests = new();

    private volatile AircraftTelemetry? _telemetry;
    private volatile IReadOnlyList<TrafficAircraft> _traffic = [];
    private volatile IReadOnlyList<NearbyAirport> _nearbyAirports = [];
    private volatile string _detail = "Starting";

    public AircraftTelemetry? Telemetry => _telemetry;
    public IReadOnlyList<TrafficAircraft> Traffic => _traffic;
    public IReadOnlyList<NearbyAirport> NearbyAirports => _nearbyAirports;
    public SimStatus Status => new(_telemetry is not null, "Live", _detail);

    public async Task<AirportLayout?> RequestAirportAsync(string icao, CancellationToken cancellationToken)
    {
        if (_telemetry is null) return null;
        var request = new AirportRequest(icao, new(TaskCreationOptions.RunContinuationsAsynchronously));
        _airportRequests.Enqueue(request);
        try
        {
            return await request.Result.Task.WaitAsync(AirportTimeout, time, cancellationToken);
        }
        catch (TimeoutException)
        {
            logger.LogWarning("The simulator did not return airport {Icao}", icao);
            return null;
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Factory.StartNew(() => Run(stoppingToken), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private void Run(CancellationToken stop)
    {
        SimConnectApi? api = null;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                api ??= SimConnectApi.Load(options.SimConnectDllPath);
                RunSession(api, stop);
            }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                Disconnected(e.Message);
            }
            catch (Exception e)
            {
                logger.LogError(e, "SimConnect session failed");
                Disconnected($"SimConnect session failed: {e.Message}");
            }
            stop.WaitHandle.WaitOne(RetryInterval);
        }
    }

    private void RunSession(SimConnectApi api, CancellationToken stop)
    {
        if (api.Open(out var handle, "OpenATC", 0, 0, 0, 0) < 0)
        {
            Disconnected("Waiting for Microsoft Flight Simulator to start");
            return;
        }

        var session = new Session(this, api, handle, time, logger);
        try
        {
            session.Subscribe();
            if (_telemetry is null) SetDetail($"Connected through {api.Path}; waiting for aircraft data");

            var lastMessage = time.GetTimestamp();
            while (!stop.IsCancellationRequested)
            {
                var result = api.GetNextDispatch(handle, out var message, out var size);
                if (result >= 0 && message != 0)
                {
                    lastMessage = time.GetTimestamp();
                    if (session.Handle(message, (int)size)) continue;
                    Disconnected("The simulator was closed");
                    return;
                }

                // E_FAIL only means the queue is empty; anything else is a broken pipe.
                if (result < 0 && result != SimConnectApi.EFail)
                {
                    Disconnected($"Lost the simulator connection (0x{result:X8})");
                    return;
                }

                // A crashed sim can also look like an empty queue. Reopening settles it, and is harmless
                // when the sim is merely paused because the last known state is kept meanwhile.
                if (time.GetElapsedTime(lastMessage) > SilenceBeforeReconnect) return;

                session.SendDueRequests();
                stop.WaitHandle.WaitOne(PollInterval);
            }
        }
        finally
        {
            session.Abandon();
            api.Close(handle);
        }
    }

    private void Disconnected(string detail)
    {
        _telemetry = null;
        _traffic = [];
        _nearbyAirports = [];
        while (_airportRequests.TryDequeue(out var request)) request.Result.TrySetResult(null);
        SetDetail(detail);
    }

    private void SetDetail(string detail)
    {
        if (_detail == detail) return;
        _detail = detail;
        logger.LogInformation("Simulator: {Detail}", detail);
    }

    /// <summary>State that belongs to one open connection. Used only from the SimConnect thread.</summary>
    private sealed class Session(LiveSimConnectClient owner, SimConnectApi api, nint handle, TimeProvider time, ILogger logger)
    {
        /// <summary>What each packet asked for, so an exception from the sim can be traced to its cause.</summary>
        private readonly Dictionary<uint, string> _sent = [];
        private readonly List<TrafficAircraft> _trafficBatch = [];
        private readonly List<NearbyAirport> _airportBatch = [];

        private long? _trafficSentAt, _airportListSentAt, _airportSentAt;
        private AirportRequest? _airport;
        private AirportReader _airportReader = new();
        private uint _airportRequestId = FirstAirportRequestId;
        private uint _airportPacket;

        public void Subscribe()
        {
            for (var i = 0; i < SimVars.All.Count; i++)
                Define(AircraftId, SimVars.All[i], SimConnectApi.DatatypeString256, (uint)i);
            foreach (var variable in TrafficVars.All)
                Define(TrafficId, variable, SimConnectApi.DatatypeString128, uint.MaxValue);
            foreach (var field in AirportReader.Definition)
                Send(api.AddToFacilityDefinition(handle, AirportDefinitionId, field), $"airport field {field}");

            Send(api.RequestDataOnSimObject(handle, AircraftId, AircraftId, SimConnectApi.ObjectIdUser,
                SimConnectApi.PeriodSecond, SimConnectApi.RequestFlagTagged, 0, 0, 0), "aircraft data request");
        }

        public void SendDueRequests()
        {
            if (owner._telemetry is null) return;

            if (IsDue(_trafficSentAt, TrafficInterval))
            {
                _trafficSentAt = time.GetTimestamp();
                _trafficBatch.Clear();
                Send(api.RequestDataOnSimObjectType(handle, TrafficId, TrafficId, TrafficRadiusM, SimConnectApi.SimObjectTypeAircraft), "traffic request");
            }
            if (IsDue(_airportListSentAt, AirportListInterval))
            {
                _airportListSentAt = time.GetTimestamp();
                _airportBatch.Clear();
                Send(api.RequestFacilitiesList(handle, SimConnectApi.FacilityListAirport, AirportListId), "airport list request");
            }

            if (_airport is not null && IsDue(_airportSentAt, AirportTimeout)) FinishAirport(null);
            if (_airport is null && owner._airportRequests.TryDequeue(out _airport))
            {
                _airportSentAt = time.GetTimestamp();
                _airportReader = new AirportReader();
                _airportPacket = Send(api.RequestFacilityData(handle, AirportDefinitionId, ++_airportRequestId, _airport.Icao, ""), $"airport {_airport.Icao}");
            }
        }

        /// <returns>False when the simulator is shutting down.</returns>
        public bool Handle(nint message, int size)
        {
            if (size < RecvHeaderSize) return true;

            switch (ReadUInt(message, 8))
            {
                case SimConnectApi.RecvQuit:
                    return false;

                case SimConnectApi.RecvException when size >= RecvHeaderSize + 8:
                    var packet = ReadUInt(message, 16);
                    if (_airport is not null && packet == _airportPacket)
                    {
                        FinishAirport(null);
                        break;
                    }
                    logger.LogWarning("SimConnect exception {Code} for {Source}", ReadUInt(message, 12),
                        _sent.GetValueOrDefault(packet, "unknown request"));
                    break;

                case SimConnectApi.RecvSimObjectData when size > SimObjectDataOffset && ReadUInt(message, 12) == AircraftId:
                    var telemetry = SimVars.Decode(Payload(message, size, SimObjectDataOffset), (int)ReadUInt(message, 36), time.GetUtcNow());
                    owner._telemetry = telemetry.IsMenuPlaceholder ? null : telemetry;
                    if (telemetry.IsMenuPlaceholder) owner._traffic = [];
                    owner.SetDetail(telemetry.IsMenuPlaceholder
                        ? "Connected to the simulator, but no flight is loaded"
                        : "Receiving aircraft data");
                    break;

                case SimConnectApi.RecvSimObjectDataByType when size >= SimObjectDataOffset && ReadUInt(message, 12) == TrafficId:
                    if (TrafficVars.Decode(ReadUInt(message, 16), Payload(message, size, SimObjectDataOffset)) is { IsPilot: false } aircraft)
                        _trafficBatch.Add(aircraft);
                    if (ReadUInt(message, 28) >= ReadUInt(message, 32)) owner._traffic = [.. _trafficBatch];
                    break;

                case SimConnectApi.RecvAirportList when size >= AirportListOffset:
                    AddAirports(message, size);
                    break;

                case SimConnectApi.RecvFacilityData when size > FacilityDataOffset && ReadUInt(message, 12) == _airportRequestId:
                    _airportReader.Add(ReadUInt(message, 24), ReadUInt(message, 32), Payload(message, size, FacilityDataOffset));
                    break;

                case SimConnectApi.RecvFacilityDataEnd when size >= RecvHeaderSize + 4 && ReadUInt(message, 12) == _airportRequestId:
                    FinishAirport(_airportReader.Build());
                    break;
            }
            return true;
        }

        public void Abandon() => FinishAirport(null);

        private void AddAirports(nint message, int size)
        {
            var count = Math.Min(ReadUInt(message, 16), (uint)(size - AirportListOffset) / AirportListItemSize);
            for (var i = 0; i < count; i++)
            {
                var r = new PayloadReader(Payload(message, AirportListOffset + (i + 1) * AirportListItemSize, AirportListOffset + i * AirportListItemSize));
                var icao = r.Text(9);
                r.Text(3);
                _airportBatch.Add(new(icao, r.Double(), r.Double()));
            }
            if (ReadUInt(message, 20) + 1 >= ReadUInt(message, 24)) owner._nearbyAirports = [.. _airportBatch];
        }

        private void FinishAirport(AirportLayout? layout)
        {
            _airport?.Result.TrySetResult(layout);
            _airport = null;
        }

        private void Define(uint definition, SimVars.Variable variable, uint textType, uint datumId) =>
            Send(api.AddToDataDefinition(handle, definition, variable.Name, variable.Unit,
                variable.IsText ? textType : SimConnectApi.DatatypeFloat64, 0, datumId), variable.Name);

        private uint Send(int result, string what)
        {
            if (result < 0) throw new InvalidOperationException($"SimConnect rejected {what} (0x{result:X8})");
            if (api.GetLastSentPacketId(handle, out var packet) < 0) return 0;
            // Enough for setup and the first requests of each kind; the periodic ones must not pile up.
            if (_sent.Count < 200) _sent[packet] = what;
            return packet;
        }

        private bool IsDue(long? since, TimeSpan interval) => since is null || time.GetElapsedTime(since.Value) >= interval;

        private static uint ReadUInt(nint message, int offset) => unchecked((uint)Marshal.ReadInt32(message, offset));

        private static byte[] Payload(nint message, int end, int start)
        {
            var bytes = new byte[end - start];
            Marshal.Copy(message + start, bytes, 0, bytes.Length);
            return bytes;
        }
    }
}
