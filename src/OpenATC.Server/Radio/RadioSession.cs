using System.Diagnostics;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using OpenATC.Server.Services;
using OpenATC.Server.SimConnect;
using OpenATC.Server.Speech;
using OpenATC.Server.Tools;
using OpenATC.Server.Voice;

namespace OpenATC.Server.Radio;

[JsonConverter(typeof(JsonStringEnumConverter<RadioEntryKind>))]
public enum RadioEntryKind { Pilot, Atc, Static, Notice }

/// <summary>One line of the radio transcript.</summary>
/// <param name="Frequency">What the call was made on. Null for notices, which are not radio calls.</param>
public sealed record RadioEntry(long Id, DateTimeOffset At, RadioEntryKind Kind, string Text, string? Frequency = null, string? Station = null)
{
    public ControllerRole? Role => Station is null ? null : ControllerStation.RoleOf(Station);
}

/// <summary>
/// The radio behind the Web UI: takes the pilot's calls and the watcher's events one at a time, has the brain answer them,
/// speaks the answers and keeps the transcript. Events themselves never appear anywhere but in the log.
/// </summary>
public sealed class RadioSession(
    AtcStateMachine atc, ISimConnectClient sim, OpenAtcOptions options, TimeProvider time, IServiceProvider services,
    ILogger<RadioSession> logger, RadioVoice? voice = null) : BackgroundService
{
    private const int TranscriptLimit = 300;

    private sealed record Turn(string? PilotText = null, AtcEvent? Event = null, AtcSnapshot? RaisedIn = null, TaskCompletionSource? NewFlight = null);

    private readonly Channel<Turn> _turns = Channel.CreateUnbounded<Turn>();
    private readonly Lock _lock = new();
    private readonly List<RadioEntry> _transcript = [];
    private readonly List<Subscription> _subscribers = [];
    private readonly Lazy<IAtcBrain?> _brain = new(() => options.Web ? services.GetService<IAtcBrain>() ?? Brains.Create(services) : null);
    private CancellationTokenSource _currentFlight = new();
    private long _lastId;
    private int _pending;
    private volatile bool _thinking;
    private volatile bool _pilotTalking;

    /// <summary>Whether this service is the pilot's radio. If not, a chat client on /mcp is.</summary>
    public bool Active => options.Web;

    public bool Thinking => _thinking;

    /// <summary>The pilot is holding the button, or the words are still being recognized. ATC does not start a call then.</summary>
    public bool PilotTalking { get => _pilotTalking; set => _pilotTalking = value; }

    /// <summary>A call is being made or answered, or is still on the air.</summary>
    public bool Busy => _pilotTalking || Volatile.Read(ref _pending) > 0 || voice?.Speaking == true;

    public IAtcBrain? Brain => _brain.Value;

    /// <summary>Why nobody would answer, whatever the radio is tuned to.</summary>
    public string? Problem => !Active ? "OpenATC was started for another chat client. To use the radio here, start it with start-radio.bat."
        : Brain is null ? "No AI is set up to answer. Install OpenCode, Claude Code, Codex or Antigravity CLI (agy), or set Brain in config/openatc.json."
        : Brain.Problem;

    /// <summary>The pilot presses the transmit button. The answer appears in the transcript later.</summary>
    public RadioEntry Transmit(string text)
    {
        var (_, gate, _, _) = atc.Snapshot();
        var entry = Add(RadioEntryKind.Pilot, text, gate.Radio, gate.RadioName);
        Queue(new(PilotText: text));
        return entry;
    }

    /// <summary>A controller should speak first.</summary>
    public void Raise(AtcEvent atcEvent, AtcSnapshot raisedIn) => Queue(new(Event: atcEvent, RaisedIn: raisedIn));

    /// <summary>Forgets the flight and everything said on it, including a reply that is still being made.</summary>
    public Task StartNewFlightAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock) _currentFlight.Cancel();
        Queue(new(NewFlight: done));
        return done.Task;
    }

    public void Notify(string text) => Add(RadioEntryKind.Notice, text, null, null);

    /// <summary>Puts words in the call box for the pilot to check and send.</summary>
    public void Draft(string text) => Show(new("draft", text));

    /// <summary>Tells the pilot something for a moment, outside the transcript.</summary>
    public void Hint(string text) => Show(new("hint", text));

    public void ShowMicrophone(MicrophonePhase phase, float level) => Show(new("microphone", new { Phase = phase, Level = level }));

    private void Show(RadioChange change)
    {
        lock (_lock) Publish(change);
    }

    private void Queue(Turn turn)
    {
        Interlocked.Increment(ref _pending);
        _turns.Writer.TryWrite(turn);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var turn in _turns.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                if (turn.NewFlight is { } done) StartNewFlight(done);
                else await AnswerAsync(turn, stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(e, "The radio failed on a call");
                if (turn.PilotText is not null) Notify("Something went wrong inside OpenATC. The details are in its log.");
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
                Think(false);
            }
        }
    }

    private void StartNewFlight(TaskCompletionSource done)
    {
        atc.Reset();
        if (_brain.IsValueCreated) _brain.Value?.Reset();
        voice?.Silence();
        lock (_lock)
        {
            _currentFlight = new();
            _transcript.Clear();
            Publish(RadioChange.Transcript);
        }
        done.SetResult();
    }

    private async Task AnswerAsync(Turn turn, CancellationToken stoppingToken)
    {
        CancellationToken flight;
        lock (_lock) flight = _currentFlight.Token;
        // Belongs to the flight that is about to be forgotten.
        if (flight.IsCancellationRequested) return;

        var before = atc.Snapshot();
        var gate = before.Gate;
        if (turn.RaisedIn is { } raised)
        {
            // The pilot was quicker, and that call has changed the situation the event was about.
            if (gate.Status != raised.Gate.Status || before.State != raised.State || Problem is not null) return;
        }
        else if (gate.Status == RadioStatus.SIM_DISCONNECTED)
        {
            Notify($"ATC is unavailable. {sim.Status.Detail}");
            return;
        }
        else if (Problem is { } problem)
        {
            Notify(problem);
            return;
        }
        else if (gate.Status == RadioStatus.NO_RESPONSE)
        {
            // Nobody hears this, so there is nothing for a model to decide, or to give away.
            var silence = $"[static - no response on {RadioFrequency.Format(gate.Radio!.ActiveKhz)}]";
            Add(RadioEntryKind.Static, silence, gate.Radio, null);
            voice?.Transmit(silence, voice.CurrentSpeaker());
            return;
        }

        Think(true);
        var started = Stopwatch.GetTimestamp();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, flight);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, options.Brain.TimeoutSeconds)));
        string? reply;
        try
        {
            var context = await ActivatorUtilities.CreateInstance<AtcTools>(services).GetAtcContext(limit.Token);
            reply = RadioReply.Clean(await Brain!.ReplyAsync(new(turn.PilotText ?? turn.Event!.Text, context), limit.Token));
        }
        catch (Exception e) when (e is BrainException or OperationCanceledException)
        {
            stoppingToken.ThrowIfCancellationRequested();
            if (flight.IsCancellationRequested) return;
            var reason = e is BrainException ? e.Message : $"{Brain!.Name} took longer than {options.Brain.TimeoutSeconds} seconds.";
            logger.LogWarning(e.InnerException, "No answer to \"{Call}\": {Reason}", turn.PilotText ?? turn.Event!.Label, reason);
            // An event is the system's own business, so its failure is not shown either.
            if (turn.PilotText is not null) Notify($"No answer from ATC. {reason}");
            return;
        }
        logger.LogInformation("{Brain} answered after {Delay} ms", Brain.Name, (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        if (flight.IsCancellationRequested) return;
        if (reply is null)
        {
            if (turn.PilotText is not null) Notify("ATC had nothing to say to that. Call again if you need an answer.");
            return;
        }

        var after = atc.Snapshot();
        var station = Answering(before, after.State);
        if (RadioReply.IsStatic(reply)) Add(RadioEntryKind.Static, reply, gate.Radio, null);
        else Add(RadioEntryKind.Atc, reply, gate.Radio, station?.Name);
        // Who was tuned when the call was made, even if the pilot has changed frequency since.
        voice?.Transmit(reply, voice.SpeakerFor(station, after with { Gate = gate }));
    }

    /// <summary>The controller who gave the answer. On first contact only the answer itself has named them.</summary>
    private static ControllerStation? Answering(AtcSnapshot before, AtcState after) => before.Gate switch
    {
        { Status: RadioStatus.WRONG_PREVIOUS } => before.State.PreviousController,
        { InitialContact: true } => after.PreviousController ?? after.Controller,
        _ => before.State.Controller,
    };

    private void Think(bool thinking)
    {
        if (_thinking == thinking) return;
        _thinking = thinking;
        Show(RadioChange.Status);
    }

    private RadioEntry Add(RadioEntryKind kind, string text, ComRadio? radio, string? station)
    {
        lock (_lock)
        {
            var entry = new RadioEntry(++_lastId, time.GetUtcNow(), kind, text, radio is null ? null : RadioFrequency.Format(radio.ActiveKhz), station);
            _transcript.Add(entry);
            if (_transcript.Count > TranscriptLimit) _transcript.RemoveAt(0);
            Publish(new("entry", entry));
            return entry;
        }
    }

    private void Publish(RadioChange change)
    {
        foreach (var subscriber in _subscribers) subscriber.Write(change);
    }

    public IReadOnlyList<RadioEntry> Transcript
    {
        get { lock (_lock) return [.. _transcript]; }
    }

    /// <summary>Everything that changes from now on, starting with a request to show the transcript.</summary>
    public Subscription Subscribe()
    {
        lock (_lock)
        {
            var subscription = new Subscription(this);
            subscription.Write(RadioChange.Transcript);
            _subscribers.Add(subscription);
            return subscription;
        }
    }

    public sealed class Subscription(RadioSession session) : IDisposable
    {
        private readonly Channel<RadioChange> _changes = Channel.CreateUnbounded<RadioChange>();
        public ChannelReader<RadioChange> Changes => _changes.Reader;

        internal void Write(RadioChange change) => _changes.Writer.TryWrite(change);

        /// <summary>Asks for a fresh status, unless the reader is behind already.</summary>
        internal void Tick()
        {
            if (_changes.Reader.Count == 0) Write(RadioChange.Status);
        }

        public void Dispose()
        {
            lock (session._lock) session._subscribers.Remove(this);
        }
    }
}

/// <param name="Event">What the page calls it.</param>
/// <param name="Data">Null for the two below, whose data is looked up when it is sent.</param>
public sealed record RadioChange(string Event, object? Data = null)
{
    public static readonly RadioChange Status = new("state");
    public static readonly RadioChange Transcript = new("transcript");
}
