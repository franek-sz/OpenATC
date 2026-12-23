using System.Text.RegularExpressions;
using SherpaOnnx;

namespace OpenATC.Server.Voice;

/// <summary>A speech engine. Returns null when it cannot serve the request, so the next engine gets it.</summary>
public interface ITtsProvider
{
    string Name { get; }
    IReadOnlyList<string> InstalledVoices { get; }

    /// <param name="voices">Voices that suit the speaker, best first.</param>
    /// <param name="text">Already normalized; contains no digits or codes.</param>
    AudioClip? Synthesize(string text, IEnumerable<ControllerVoice> voices);
}

/// <summary>Piper neural voices, run on the CPU inside this process.</summary>
public sealed partial class PiperTts(OpenAtcOptions options, VoiceCatalog catalog, ILogger<PiperTts> logger) : ITtsProvider, IDisposable
{
    /// <summary>
    /// A voice holds on to memory for the longest text it has ever read: over 1 GB for a full clearance, about 0.3 GB
    /// for phrases of this length. The simulator needs that memory.
    /// </summary>
    private const int PhraseLength = 60;

    /// <summary>No region's cast needs more, and a flight should not collect the voices of every country it crosses.</summary>
    private const int MaxLoaded = 2;

    private readonly Lock _lock = new();
    /// <summary>Most recently used last.</summary>
    private readonly List<(string Model, OfflineTts Engine)> _loaded = [];
    /// <summary>Voices that would not load, so they are not tried on every call.</summary>
    private readonly HashSet<string> _broken = [];

    public string Name => "Piper";

    public IReadOnlyList<string> InstalledVoices => !Directory.Exists(options.Voice.VoicesFolder) ? [] :
        [.. Directory.GetDirectories(options.Voice.VoicesFolder).Where(d => ModelFile(d) is not null && File.Exists(Path.Combine(d, "tokens.txt"))).Select(d => Path.GetFileName(d)).Order()];

    public AudioClip? Synthesize(string text, IEnumerable<ControllerVoice> voices)
    {
        lock (_lock)
            foreach (var voice in voices)
                if (Load(voice.Model) is { } engine)
                    return Speak(engine, voice, text);
        return null;
    }

    private AudioClip? Speak(OfflineTts engine, ControllerVoice voice, string text)
    {
        // Raising the pitch also shortens the speech, so it is spoken that much slower first.
        var speed = (float)(Math.Clamp(options.Voice.SpeechRate, 0.5, 2) / voice.Pitch);
        var speaker = Math.Clamp(voice.Speaker, 0, Math.Max(0, engine.NumSpeakers - 1));
        var samples = new List<float>();
        foreach (var phrase in Phrases(text))
        {
            var audio = engine.Generate(phrase, speed, speaker);
            if (audio.NumSamples > 0) samples.AddRange(audio.Samples);
            audio.Dispose();
        }
        return samples.Count > 1 ? new(Resample([.. samples], voice.Pitch), engine.SampleRate) : null;
    }

    /// <summary>Splits where a controller would pause, or between words when a phrase has no comma to pause at.</summary>
    internal static List<string> Phrases(string text)
    {
        var phrases = new List<string>();
        foreach (var part in PhraseEnd().Split(text).SelectMany(p => p.Length <= PhraseLength * 3 / 2 ? [p] : p.Split(' ')))
        {
            if (part.Length == 0) continue;
            if (phrases.Count > 0 && phrases[^1].Length + part.Length < PhraseLength) phrases[^1] += " " + part;
            else phrases.Add(part);
        }
        return phrases;
    }

    private OfflineTts? Load(string model)
    {
        if (_broken.Contains(model)) return null;
        if (_loaded.FindIndex(l => l.Model == model) is >= 0 and var index)
        {
            var known = _loaded[index];
            _loaded.RemoveAt(index);
            _loaded.Add(known);
            return known.Engine;
        }
        var folder = Path.Combine(options.Voice.VoicesFolder, model);
        // Not remembered as broken: the voice may be installed while OpenATC runs.
        if (ModelFile(folder) is not { } file) return null;
        try
        {
            var tokens = Path.Combine(folder, "tokens.txt");
            if (catalog.AccentOf(model) is { } accent) tokens = EnglishAccent.Prepare(file, tokens, accent);

            var config = new OfflineTtsConfig();
            config.Model.Vits.Model = file;
            config.Model.Vits.Tokens = tokens;
            config.Model.Vits.DataDir = Path.Combine(folder, "espeak-ng-data");
            // The simulator needs the processor more than ATC does.
            config.Model.NumThreads = 2;
            config.Model.Provider = "cpu";
            var engine = new OfflineTts(config);
            if (engine.SampleRate <= 0) throw new InvalidDataException("The voice files are incomplete.");
            while (_loaded.Count >= MaxLoaded)
            {
                _loaded[0].Engine.Dispose();
                _loaded.RemoveAt(0);
            }
            _loaded.Add((model, engine));
            logger.LogInformation("Voice {Voice} loaded", model);
            return engine;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or DllNotFoundException or BadImageFormatException)
        {
            logger.LogWarning("Voice {Voice} cannot be used: {Message}", model, e.Message);
            _broken.Add(model);
            return null;
        }
    }

    private static string? ModelFile(string folder) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.onnx").FirstOrDefault() : null;

    internal static float[] Resample(float[] samples, double step)
    {
        if (Math.Abs(step - 1) < 1e-6) return samples;
        var output = new float[(int)((samples.Length - 1) / step)];
        for (var i = 0; i < output.Length; i++)
        {
            var position = i * step;
            var index = (int)position;
            output[i] = (float)(samples[index] + (samples[index + 1] - samples[index]) * (position - index));
        }
        return output;
    }

    [GeneratedRegex(@"(?<=[,.;:!?])\s+")]
    private static partial Regex PhraseEnd();

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var (_, engine) in _loaded) engine.Dispose();
            _loaded.Clear();
        }
    }
}
