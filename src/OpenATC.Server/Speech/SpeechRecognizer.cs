using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using OpenATC.Server.Voice;
using SherpaOnnx;

namespace OpenATC.Server.Speech;

public interface ISpeechRecognizer
{
    /// <summary>Models to choose from, best first. Empty when there is nothing to choose.</summary>
    IReadOnlyList<string> Models { get; }

    /// <summary>Why it cannot understand anything, in words for the pilot. Null when it can.</summary>
    string? Problem { get; }

    /// <summary>Gets ready, so that the first call does not wait for it, or frees its memory when speech is turned off.</summary>
    void Prepare();

    /// <param name="speech">As <see cref="SpeechAudioFilter.Prepare"/> returns it.</param>
    /// <returns>What was said. Null when no words were recognized.</returns>
    /// <exception cref="SpeechException">It failed, with a message for the pilot.</exception>
    Task<string?> TranscribeAsync(AudioClip speech, SpeechHints hints, CancellationToken cancellationToken);
}

/// <summary>The microphone or the recognition failed, with a message for the pilot.</summary>
public sealed class SpeechException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Understands English on the CPU inside this process, with NVIDIA Parakeet or OpenAI Whisper models.</summary>
public sealed class SherpaRecognizer(OpenAtcOptions options, ILogger<SherpaRecognizer> logger) : ISpeechRecognizer, IDisposable
{
    /// <summary>All model folders start with it, so it tells the pilot nothing.</summary>
    private const string Prefix = "sherpa-onnx-";

    private readonly Lock _lock = new();
    private (string Model, float HotwordsScore, OfflineRecognizer Engine)? _loaded;
    /// <summary>Models that would not load, so they are not tried on every call.</summary>
    private readonly HashSet<string> _broken = [];

    public IReadOnlyList<string> Models => [.. Installed().Select(m => m.StartsWith(Prefix) ? m[Prefix.Length..] : m)];

    public string? Problem => Installed().Count > 0 ? null : "Speech recognition is not installed. Run scripts\\install-stt.ps1, then try again.";

    private List<string> Installed() => !Directory.Exists(options.Stt.ModelsFolder) ? [] :
        [.. Directory.GetDirectories(options.Stt.ModelsFolder).Where(d => ModelFiles.Find(d) is not null).Select(d => Path.GetFileName(d))
            // Parakeet v2 gets the most numbers right for the time it takes, v3 comes next.
            .OrderByDescending(m => m.Contains("parakeet", StringComparison.OrdinalIgnoreCase)).ThenBy(m => m)];

    public void Prepare()
    {
        lock (_lock)
        {
            if (options.Stt.Enabled) Load();
            else Unload();
        }
    }

    public Task<string?> TranscribeAsync(AudioClip speech, SpeechHints hints, CancellationToken cancellationToken) =>
        Task.Run(() => Transcribe(speech, hints), cancellationToken);

    private string? Transcribe(AudioClip speech, SpeechHints hints)
    {
        lock (_lock)
        {
            if (Load() is not var (_, score, engine)) return null;
            var started = Stopwatch.GetTimestamp();
            var hotwords = score > 0 ? string.Join('/', hints.Words) : null;
            string? text = null;
            // Parakeet finds no words at all in one call out of thirty, and does when the same speech starts a little earlier or later.
            foreach (var attempt in Attempts(speech))
                if ((text = Transcript.Clean(Decode(engine, attempt, hotwords))) is not null) break;
            logger.LogInformation("Understood {Length:0.0} s of speech after {Delay} ms: {Text}", speech.Duration.TotalSeconds,
                (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds, text ?? "nothing");
            return text;
        }
    }

    private static IEnumerable<AudioClip> Attempts(AudioClip speech)
    {
        yield return speech;
        // Only takes away silence, of which there is twice as much.
        yield return speech with { Samples = speech.Samples[Math.Min(speech.SampleRate / 10, speech.Samples.Length)..] };
        yield return SpeechAudioFilter.Pad(speech, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(500));
        yield return SpeechAudioFilter.Pad(speech, TimeSpan.FromMilliseconds(100), TimeSpan.Zero);
    }

    private static string Decode(OfflineRecognizer engine, AudioClip speech, string? hotwords)
    {
        using var stream = hotwords is null ? engine.CreateStream()
            : new OfflineStream(CreateStreamWithHotwords(HandleOf(engine).Handle, Encoding.UTF8.GetBytes(hotwords + '\0')));
        stream.AcceptWaveform(speech.SampleRate, speech.Samples);
        engine.Decode(stream);
        return stream.Result.Text;
    }

    // The library can do this, but its .NET classes do not offer it.
    [DllImport("sherpa-onnx-c-api", EntryPoint = "SherpaOnnxCreateOfflineStreamWithHotwords")]
    private static extern nint CreateStreamWithHotwords(nint recognizer, byte[] hotwords);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_handle")]
    private static extern ref HandleRef HandleOf(OfflineRecognizer recognizer);

    private (string Model, float HotwordsScore, OfflineRecognizer Engine)? Load()
    {
        var installed = Installed().Where(m => !_broken.Contains(m)).ToList();
        var model = string.IsNullOrWhiteSpace(options.Stt.Model) ? null
            : installed.FirstOrDefault(m => m.Contains(options.Stt.Model, StringComparison.OrdinalIgnoreCase));
        model ??= installed.FirstOrDefault();
        if (model is null) return null;
        if (_loaded is { } loaded && loaded.Model == model) return loaded;

        Unload();
        try
        {
            var files = ModelFiles.Find(Path.Combine(options.Stt.ModelsFolder, model))!;
            // Without words to expect, the search for them would only make the result worse.
            var score = files.Vocabulary is null ? 0 : (float)Math.Clamp(options.Stt.HotwordsScore, 0, 5);
            var engine = new OfflineRecognizer(Configure(files, score));
            // The first use is slow, so it is spent on silence.
            Decode(engine, new(new float[16000], 16000), null);
            _loaded = (model, score, engine);
            logger.LogInformation("Speech model {Model} loaded", model);
            return _loaded;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or DllNotFoundException or BadImageFormatException)
        {
            logger.LogWarning("Speech model {Model} cannot be used: {Message}", model, e.Message);
            _broken.Add(model);
            return null;
        }
    }

    private void Unload()
    {
        _loaded?.Engine.Dispose();
        _loaded = null;
    }

    private OfflineRecognizerConfig Configure(ModelFiles files, float hotwordsScore)
    {
        var config = new OfflineRecognizerConfig();
        config.ModelConfig.Tokens = files.Tokens;
        config.ModelConfig.NumThreads = options.Stt.ThreadsToUse;
        config.ModelConfig.Provider = "cpu";
        if (files.Joiner is not null)
        {
            config.ModelConfig.Transducer.Encoder = files.Encoder;
            config.ModelConfig.Transducer.Decoder = files.Decoder;
            config.ModelConfig.Transducer.Joiner = files.Joiner;
            config.ModelConfig.ModelType = "nemo_transducer";
            if (hotwordsScore > 0)
            {
                config.DecodingMethod = "modified_beam_search";
                config.HotwordsScore = hotwordsScore;
                config.ModelConfig.ModelingUnit = "bpe";
                config.ModelConfig.BpeVocab = files.Vocabulary;
            }
        }
        else
        {
            config.ModelConfig.Whisper.Encoder = files.Encoder;
            config.ModelConfig.Whisper.Decoder = files.Decoder;
            config.ModelConfig.Whisper.Language = "en";
            config.ModelConfig.Whisper.Task = "transcribe";
        }
        return config;
    }

    /// <param name="Joiner">Only transducers like Parakeet have one.</param>
    /// <param name="Vocabulary">Needed to tell a transducer which words to expect.</param>
    private sealed record ModelFiles(string Tokens, string Encoder, string Decoder, string? Joiner, string? Vocabulary)
    {
        /// <summary>Null when the folder does not hold a complete model.</summary>
        public static ModelFiles? Find(string folder)
        {
            if (First("*tokens.txt") is not { } tokens || First("*encoder*.onnx") is not { } encoder || First("*decoder*.onnx") is not { } decoder) return null;
            var joiner = First("*joiner*.onnx");
            return new(tokens, encoder, decoder, joiner, joiner is null ? null : First("bpe.vocab"));

            // Whisper comes in two sizes; the smaller one is as good and much faster.
            string? First(string pattern) => Directory.EnumerateFiles(folder, pattern).OrderByDescending(f => f.Contains("int8")).FirstOrDefault();
        }
    }

    public void Dispose()
    {
        lock (_lock) Unload();
    }
}
