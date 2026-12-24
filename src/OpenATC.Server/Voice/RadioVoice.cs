using System.Diagnostics;
using System.Threading.Channels;
using OpenATC.Server.Services;

namespace OpenATC.Server.Voice;

/// <summary>Who is transmitting, if anybody, as the pilot's radio is tuned.</summary>
public sealed record Speaker(RadioStatus Status, ControllerRole Role, string? Airport, PhraseologyStyle Style, string? Callsign);

/// <summary>Turns what ATC writes into what the pilot hears, one transmission at a time.</summary>
public sealed class RadioVoice(
    AtcStateMachine atc, AirportDirectory airports, VoiceCatalog catalog, IEnumerable<ITtsProvider> engines,
    IAudioOutput output, OpenAtcOptions options, ILogger<RadioVoice> logger) : BackgroundService
{
    private const int StaticSampleRate = 22050;

    /// <summary>Calls that pile up behind this many are stale by the time they could be heard.</summary>
    private readonly Channel<(string? Text, Speaker Speaker)> _queue =
        Channel.CreateBounded<(string?, Speaker)>(new BoundedChannelOptions(6) { FullMode = BoundedChannelFullMode.DropOldest });

    private readonly Lock _lock = new();
    private CancellationTokenSource _silence = new();
    private volatile bool _playing;
    private volatile bool _muted;

    internal int Waiting => _queue.Reader.Count;

    /// <summary>Whether a controller is on the air or about to be.</summary>
    public bool Speaking => _playing || _queue.Reader.Count > 0;

    /// <summary>Muting also cuts off what is being said.</summary>
    public bool Muted
    {
        get => _muted;
        set
        {
            _muted = value;
            if (value) Silence();
        }
    }

    /// <summary>Drops the current transmission and those waiting behind it.</summary>
    public void Silence()
    {
        while (_queue.Reader.TryRead(out _)) { }
        lock (_lock)
        {
            _silence.Cancel();
            _silence = new();
        }
    }

    public Speaker CurrentSpeaker()
    {
        var snapshot = atc.Snapshot();
        // After a handoff the state already names the next controller, but the one still tuned is talking.
        var station = snapshot.Gate.Status == RadioStatus.WRONG_PREVIOUS ? snapshot.State.PreviousController : snapshot.State.Controller;
        return SpeakerFor(station, snapshot);
    }

    /// <param name="station">Who is talking, if known.</param>
    public Speaker SpeakerFor(ControllerStation? station, AtcSnapshot snapshot)
    {
        var (state, gate, telemetry, _) = snapshot;
        var role = station?.Role ?? gate.Radio?.StationType.ToUpperInvariant() switch
        {
            "CLR" => ControllerRole.Delivery,
            "GND" => ControllerRole.Ground,
            "TWR" => ControllerRole.Tower,
            "DEP" => ControllerRole.Departure,
            "APPR" => ControllerRole.Approach,
            _ => ControllerRole.Unknown,
        };
        var nearest = telemetry is null ? null : airports.Nearest(telemetry);
        var relevant = Region.RelevantAirport(state, nearest);
        // A center belongs to the country below, not to the airport the flight left.
        return new(gate.Status, role, role == ControllerRole.Center ? nearest ?? relevant : relevant,
            relevant is null ? options.DefaultRegion : Region.FromAirport(relevant), state.Callsign);
    }

    /// <summary>Queues a transmission and returns at once.</summary>
    /// <returns>False when there is nothing to hear.</returns>
    public bool Transmit(string text, Speaker speaker)
    {
        // Without a simulator the chat shows a plain notice, which is not a radio call.
        if (Muted || string.IsNullOrWhiteSpace(text) || speaker.Status == RadioStatus.SIM_DISCONNECTED) return false;
        var unanswered = speaker.Status == RadioStatus.NO_RESPONSE || text.TrimStart().StartsWith("[static", StringComparison.OrdinalIgnoreCase);
        return _queue.Writer.TryWrite((unanswered ? null : text, speaker));
    }

    /// <summary>What the pilot hears, in consecutive parts that are made as they are asked for. Empty when there is nothing to hear.</summary>
    /// <param name="text">Null for the static of an unanswered call.</param>
    public IEnumerable<AudioClip> Render(string? text, Speaker speaker)
    {
        if (text is null) return [VhfRadioFilter.Static(StaticSampleRate)];
        var spoken = RadioSpeechNormalizer.Normalize(text, speaker.Style, speaker.Callsign);
        if (spoken.Length == 0) return [];
        var voices = catalog.For(speaker.Role, speaker.Airport, options.Voice.RegionalAccents).ToList();
        foreach (var engine in engines)
            if (engine.Synthesize(spoken, voices) is { } voice) return VhfRadioFilter.Transmission(voice);
        logger.LogWarning("No voice is installed, so ATC stays silent. Run scripts/install-voices.ps1");
        return [];
    }

    /// <summary>Plays a transmission while the rest of it is still being made. Completes when it has been heard.</summary>
    /// <returns>False when there was nothing to hear.</returns>
    public async Task<bool> SpeakAsync(string? text, Speaker speaker, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var parts = Channel.CreateUnbounded<AudioClip>(new() { SingleReader = true, SingleWriter = true });
        var rendering = Task.Run(() =>
        {
            try
            {
                foreach (var part in Render(text, speaker))
                {
                    parts.Writer.TryWrite(part);
                    if (cancellationToken.IsCancellationRequested) return;
                }
            }
            catch (Exception e)
            {
                // A failing voice must not take the flight's text ATC down with it.
                logger.LogError(e, "ATC speech failed");
            }
            finally
            {
                parts.Writer.Complete();
            }
        }, CancellationToken.None);

        if (!await parts.Reader.WaitToReadAsync(cancellationToken)) return false;
        logger.LogInformation("{Role} at {Airport} on the radio after {Delay} ms: {Text}", speaker.Role, speaker.Airport ?? "-",
            (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds, text ?? "static");
        await output.PlayAsync(parts.Reader.ReadAllAsync(cancellationToken), cancellationToken);
        await rendering;
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Loading a voice takes a moment and the first call should not wait for it. Also keeps startup from blocking.
        await Task.Yield();
        try
        {
            foreach (var _ in Render("Radio check", CurrentSpeaker())) { }
        }
        catch (Exception e)
        {
            logger.LogError(e, "The ATC voice could not be prepared");
        }

        while (await _queue.Reader.WaitToReadAsync(stoppingToken))
        {
            // Set before the call leaves the queue, so that there is no moment in between that looks silent.
            _playing = true;
            try
            {
                CancellationToken silence;
                lock (_lock) silence = _silence.Token;
                if (!_queue.Reader.TryRead(out var call)) continue;
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, silence);
                await SpeakAsync(call.Text, call.Speaker, stop.Token);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                // Cut off by Silence.
            }
            finally
            {
                _playing = false;
            }
        }
    }
}
