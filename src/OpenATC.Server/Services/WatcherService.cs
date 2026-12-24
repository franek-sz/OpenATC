using OpenATC.Server.Radio;
using OpenATC.Server.SimConnect;

namespace OpenATC.Server.Services;

/// <summary>Runs the <see cref="EventWatcher"/> and passes what it raises to the Radio Web UI's brain or to OpenCode. Also preloads the airports in use.</summary>
public sealed class WatcherService(
    AtcStateMachine atc, ISimConnectClient sim, AirportDirectory airports, EventWatcher watcher,
    RadioSession radio, OpenCodeClient openCode, TimeProvider time, ILogger<WatcherService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!radio.Active && !openCode.Enabled) logger.LogInformation("ATC will not speak first: neither the Radio Web UI nor an OpenCode server is in use");
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Event watcher failed");
            }
        }
    }

    private async Task TickAsync(CancellationToken cancellationToken)
    {
        var snapshot = atc.Snapshot();
        if (snapshot.Telemetry is not { } telemetry) return;

        var departure = await airports.GetAsync(snapshot.State.Origin ?? airports.Nearest(telemetry), cancellationToken);
        var destination = await airports.GetAsync(snapshot.State.Destination, cancellationToken);
        // Judged when ATC is free to talk, so that it never acts on a situation the last call has just changed.
        if (radio.Active && radio.Busy) return;
        if (watcher.Evaluate(new(snapshot, departure, destination, sim.Traffic, time.GetUtcNow())) is not { } atcEvent) return;

        logger.LogInformation("ATC event: {Label}. {Facts}", atcEvent.Label, atcEvent.Facts);
        if (radio.Active) radio.Raise(atcEvent, snapshot);
        else if (openCode.Enabled) await openCode.SendEventAsync(atcEvent.Text, $"ATC: {atcEvent.Label}", cancellationToken);
    }
}
