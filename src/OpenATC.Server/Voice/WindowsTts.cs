using System.Runtime.Versioning;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;

namespace OpenATC.Server.Voice;

/// <summary>The voices built into Windows, for when no Piper voice is installed.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsTts(OpenAtcOptions options) : ITtsProvider
{
    private const int SampleRate = 22050;

    public string Name => "Windows";

    public IReadOnlyList<string> InstalledVoices
    {
        get
        {
            using var synthesizer = new SpeechSynthesizer();
            return [.. synthesizer.GetInstalledVoices()
                .Where(v => v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName == "en").Select(v => v.VoiceInfo.Name)];
        }
    }

    public IEnumerable<AudioClip>? Synthesize(string text, IEnumerable<ControllerVoice> voices)
    {
        if (InstalledVoices is not { Count: > 0 } installed) return null;
        // Windows brings only a voice or two, so the cast's own numbers decide who sounds like what.
        var person = voices.Select(v => v.Speaker + (int)(v.Pitch * 100)).FirstOrDefault();
        var pitch = 1 + (person % 5 - 2) * 0.05;

        using var synthesizer = new SpeechSynthesizer();
        using var stream = new MemoryStream();
        synthesizer.SelectVoice(installed[person % installed.Count]);
        synthesizer.Rate = Math.Clamp((int)Math.Round((options.Voice.SpeechRate / pitch - 1) * 10) + 1, -10, 10);
        synthesizer.SetOutputToAudioStream(stream, new SpeechAudioFormatInfo(SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        synthesizer.Speak(text);
        synthesizer.SetOutputToNull();

        var bytes = stream.ToArray();
        var samples = new float[bytes.Length / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        return samples.Length < 2 ? null : [new(PiperTts.Resample(samples, pitch), SampleRate)];
    }
}
