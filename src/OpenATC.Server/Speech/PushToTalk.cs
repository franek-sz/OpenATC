using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using OpenATC.Server.Radio;
using OpenATC.Server.Voice;

namespace OpenATC.Server.Speech;

[JsonConverter(typeof(JsonStringEnumConverter<MicrophonePhase>))]
public enum MicrophonePhase { Idle, Recording, Transcribing }

/// <param name="Text">What was understood, if anything.</param>
/// <param name="Problem">Why nothing was, in words for the pilot.</param>
public sealed record SpeechTest(string? Text, string? Problem);

/// <summary>What the pilot changes under Mic &amp; PTT. Omitted values stay as they are; an empty name means the default.</summary>
public sealed record SpeechChange(
    bool? Enabled = null, string? InputDevice = null, bool? KeepMicWarm = null, bool? AutoTransmit = null, string? Model = null);

/// <summary>Turns what the pilot says while holding the button into a call on the radio.</summary>
public sealed class PushToTalk(
    RadioSession radio, ISpeechRecognizer recognizer, IMicrophone microphone, IButtonWatcher buttons, FlightVocabulary vocabulary,
    SettingsFile settings, OpenAtcOptions options, ILogger<PushToTalk> logger, IAudioOutput? output = null) : BackgroundService
{
    private const string TurnedOff = "Talking to ATC is turned off under Mic & PTT.";
    private const string InUse = "The microphone is already in use.";
    private const string NothingHeard = "Nothing was heard. Check the microphone under Mic & PTT.";
    private const string NotUnderstood = "That was not understood. Say it again.";

    /// <summary>People let go of the button on their last syllable.</summary>
    private static readonly TimeSpan Tail = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan BetweenLevels = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan TestLength = TimeSpan.FromSeconds(4);
    private static readonly JsonSerializerOptions SavedForm = new() { Converters = { new JsonStringEnumConverter() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    /// <summary>One press of the button.</summary>
    private sealed class Press
    {
        public CancellationTokenSource Released { get; } = new();
        public long Began { get; } = Stopwatch.GetTimestamp();
        /// <summary>Null while the button is held.</summary>
        public TimeSpan? Held { get; set; }
    }

    private readonly Channel<AudioClip> _calls = Channel.CreateUnbounded<AudioClip>();
    private readonly Lock _lock = new();
    private Press? _press;
    private int _waiting;

    /// <summary>Whether the pilot can talk here at all.</summary>
    public bool Active => radio.Active && options.Stt.Enabled;

    /// <summary>Why the button does nothing. Null when it works.</summary>
    public string? Problem => recognizer.Problem;

    public MicrophonePhase Phase
    {
        get
        {
            lock (_lock) return _press is not null ? MicrophonePhase.Recording : _waiting > 0 ? MicrophonePhase.Transcribing : MicrophonePhase.Idle;
        }
    }

    /// <summary>The button goes down.</summary>
    /// <returns>Why nothing is recorded, or null when it is.</returns>
    public string? Start()
    {
        if (!Active) return TurnedOff;
        if (Problem is { } problem) return problem;
        if (Begin(TimeSpan.FromSeconds(Math.Max(1, options.Stt.MaxDurationSeconds))) is not { } press) return InUse;
        _ = Task.Run(() => RecordCallAsync(press));
        return null;
    }

    /// <summary>The button is let go.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (_press is not { Held: null } press) return;
            press.Held = Stopwatch.GetElapsedTime(press.Began);
            press.Released.CancelAfter(Tail);
        }
    }

    private Press? Begin(TimeSpan limit)
    {
        Press press;
        lock (_lock)
        {
            if (_press is not null) return null;
            _press = press = new();
            press.Released.CancelAfter(limit);
        }
        ShowPhase();
        return press;
    }

    private void End()
    {
        lock (_lock) _press = null;
        ShowPhase();
    }

    private async Task RecordCallAsync(Press press)
    {
        try
        {
            var recording = await RecordAsync(press);
            if (press.Held is { } held && held < TimeSpan.FromMilliseconds(options.Stt.MinimumDurationMs)) return;
            if (press.Held is null) radio.Hint($"The call was cut off after {options.Stt.MaxDurationSeconds} seconds.");
            if (SpeechAudioFilter.Prepare(recording) is not { } speech)
            {
                radio.Hint(NothingHeard);
                return;
            }
            // Counted before the recording ends, so that ATC does not start talking in between.
            lock (_lock) _waiting++;
            _calls.Writer.TryWrite(speech);
        }
        catch (SpeechException e)
        {
            radio.Hint(e.Message);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Recording the pilot failed");
        }
        finally
        {
            End();
        }
    }

    private async Task<AudioClip> RecordAsync(Press press)
    {
        long shown = 0;
        var speech = await microphone.RecordAsync(level =>
        {
            if (shown == 0) Click();
            if (shown != 0 && Stopwatch.GetElapsedTime(shown) < BetweenLevels) return;
            shown = Stopwatch.GetTimestamp();
            radio.ShowMicrophone(MicrophonePhase.Recording, level);
        }, press.Released.Token);
        Click();
        return speech;
    }

    private void Click()
    {
        if (options.Stt.SidetoneClick) _ = output?.PlayAsync(Sound(), CancellationToken.None);

        static async IAsyncEnumerable<AudioClip> Sound()
        {
            yield return VhfRadioFilter.Click(22050);
            await Task.CompletedTask;
        }
    }

    private void ShowPhase()
    {
        // Together, or an outdated phase could be the one that stays.
        lock (_lock)
        {
            var phase = Phase;
            radio.PilotTalking = phase != MicrophonePhase.Idle;
            radio.ShowMicrophone(phase, 0);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!radio.Active) return;
        // Loading a model takes seconds. Also keeps startup from blocking.
        await Task.Yield();
        buttons.Pressed += OnPressed;
        buttons.Released += Stop;
        try
        {
            if (options.Stt.Enabled) buttons.Use(options.Stt.Ptt);
            KeepWarm();
            Prepare();
            await foreach (var speech in _calls.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    Send(await recognizer.TranscribeAsync(speech, vocabulary.Current(), stoppingToken));
                }
                catch (SpeechException e)
                {
                    radio.Hint(e.Message);
                }
                catch (Exception e)
                {
                    logger.LogError(e, "The pilot's speech could not be understood");
                    radio.Hint(NotUnderstood);
                }
                finally
                {
                    lock (_lock) _waiting--;
                    ShowPhase();
                }
            }
        }
        finally
        {
            buttons.Pressed -= OnPressed;
            buttons.Released -= Stop;
        }
    }

    private void OnPressed()
    {
        if (Start() is { } problem) radio.Hint(problem);
    }

    private void Send(string? text)
    {
        if (text is null) radio.Hint(NotUnderstood);
        else if (options.Stt.AutoTransmit) radio.Transmit(text);
        else radio.Draft(text);
    }

    private void KeepWarm() => microphone.KeepWarm(Active && options.Stt.KeepMicWarm);

    private void Prepare()
    {
        try
        {
            recognizer.Prepare();
        }
        catch (Exception e)
        {
            logger.LogError(e, "Speech recognition could not be prepared");
        }
    }

    /// <summary>Records a few seconds and says what was understood, without calling ATC.</summary>
    public async Task<SpeechTest> TestAsync(CancellationToken cancellationToken)
    {
        if (!Active) return new(null, TurnedOff);
        if (Problem is { } problem) return new(null, problem);
        if (Begin(TestLength) is not { } press) return new(null, InUse);
        try
        {
            AudioClip recording;
            try
            {
                recording = await RecordAsync(press);
            }
            finally
            {
                End();
            }
            if (SpeechAudioFilter.Prepare(recording) is not { } speech)
                return new(null, "Nothing was heard. Pick another microphone, or check that it is not muted.");
            var text = await recognizer.TranscribeAsync(speech, vocabulary.Current(), cancellationToken);
            return new(text, text is null ? NotUnderstood : null);
        }
        catch (SpeechException e)
        {
            return new(null, e.Message);
        }
    }

    /// <returns>Null when the changes are saved; otherwise why they last only until OpenATC stops.</returns>
    public string? Change(SpeechChange change)
    {
        List<(string, JsonNode?)> saved = [];
        if (change.InputDevice is { } device) saved.Add(("OpenAtc:Stt:InputDevice", options.Stt.InputDevice = device.Trim()));
        if (change.KeepMicWarm is { } warm) saved.Add(("OpenAtc:Stt:KeepMicWarm", options.Stt.KeepMicWarm = warm));
        if (change.AutoTransmit is { } automatic) saved.Add(("OpenAtc:Stt:AutoTransmit", options.Stt.AutoTransmit = automatic));
        if (change.Model is { } model) saved.Add(("OpenAtc:Stt:Model", options.Stt.Model = model.Trim()));
        if (change.Enabled is { } enabled)
        {
            saved.Add(("OpenAtc:Stt:Enabled", options.Stt.Enabled = enabled));
            if (!enabled) Stop();
            buttons.Use(enabled ? options.Stt.Ptt : new());
        }
        if (change.Enabled is not null || change.InputDevice is not null || change.KeepMicWarm is not null) KeepWarm();
        if (change.Enabled is not null || change.Model is not null) _ = Task.Run(Prepare);
        return Save([.. saved]);
    }

    /// <summary>Waits for the pilot to press a button and binds it.</summary>
    /// <returns>Whether one was pressed, and why it could not be saved, if so.</returns>
    public async Task<(bool Bound, string? Problem)> ChooseButtonAsync(TimeSpan patience, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(patience);
        try
        {
            return await buttons.CaptureAsync(limit.Token) is { } binding ? (true, Bind(binding)) : (false, null);
        }
        catch (OperationCanceledException)
        {
            return (false, null);
        }
    }

    public string? Bind(PttBinding binding)
    {
        options.Stt.Ptt = binding;
        if (options.Stt.Enabled) buttons.Use(binding);
        logger.LogInformation("Push-to-talk is now {Button}", binding.Label ?? "unbound");
        return Save(("OpenAtc:Stt:Ptt", JsonSerializer.SerializeToNode(binding, SavedForm)));
    }

    private string? Save(params (string, JsonNode?)[] values)
    {
        if (values.Length == 0) return null;
        try
        {
            settings.Save(values);
            return null;
        }
        catch (IOException e)
        {
            logger.LogWarning("The settings could not be saved: {Message}", e.Message);
            return $"This works until OpenATC stops, but could not be saved to config/openatc.json. {e.Message}";
        }
    }
}
