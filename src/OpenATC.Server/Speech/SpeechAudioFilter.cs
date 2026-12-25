using NAudio.Dsp;
using OpenATC.Server.Voice;

namespace OpenATC.Server.Speech;

/// <summary>Makes a recording easier to understand for a speech model.</summary>
public static class SpeechAudioFilter
{
    private const float LowCutHz = 80;

    /// <summary>What the louder parts of the speech are brought to. Leaves room for the peaks.</summary>
    private const double SpeechLevel = 0.12;
    private const double LeastGain = 0.25, MostGain = 40;

    /// <summary>Below this the microphone picked up a room, not a voice. A quiet room measures about 0.0003.</summary>
    private const double SilenceLevel = 0.002;

    /// <summary>Models drop the first and last syllable of speech that starts or ends at once.</summary>
    public static readonly TimeSpan Padding = TimeSpan.FromMilliseconds(200);

    /// <returns>The speech without rumble, at an even level and with silence around it. Null when nobody spoke.</returns>
    public static AudioClip? Prepare(AudioClip recording)
    {
        var speech = CutRumble(recording);
        // After the filter, because the rumble of fans and engines is louder than a quiet voice.
        var levels = Levels(speech);
        if (!levels.Any(l => l >= SilenceLevel)) return null;
        return Pad(Level(speech, levels), Padding, Padding);
    }

    internal static AudioClip CutRumble(AudioClip clip)
    {
        var filter = BiQuadFilter.HighPassFilter(clip.SampleRate, LowCutHz, 0.7071f);
        return clip with { Samples = Array.ConvertAll(clip.Samples, filter.Transform) };
    }

    private static AudioClip Level(AudioClip clip, List<double> levels)
    {
        levels.Sort();
        // The louder parts are the voice; an average would depend on how long the pilot paused.
        var gain = Math.Clamp(SpeechLevel / levels[(int)(levels.Count * 0.9)], LeastGain, MostGain);
        return clip with { Samples = Array.ConvertAll(clip.Samples, s => (float)Math.Tanh(s * gain)) };
    }

    public static AudioClip Pad(AudioClip clip, TimeSpan before, TimeSpan after)
    {
        var start = (int)(before.TotalSeconds * clip.SampleRate);
        var samples = new float[start + clip.Samples.Length + (int)(after.TotalSeconds * clip.SampleRate)];
        clip.Samples.CopyTo(samples, start);
        return clip with { Samples = samples };
    }

    /// <summary>The effective loudness of every tenth of a second.</summary>
    private static List<double> Levels(AudioClip clip)
    {
        var window = clip.SampleRate / 10;
        var levels = new List<double>(clip.Samples.Length / window + 1);
        for (var start = 0; start < clip.Samples.Length; start += window)
        {
            double sum = 0;
            foreach (var sample in clip.Samples.AsSpan(start, Math.Min(window, clip.Samples.Length - start))) sum += sample * sample;
            levels.Add(Math.Sqrt(sum / window));
        }
        return levels;
    }
}
