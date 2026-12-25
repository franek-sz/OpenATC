using NAudio.Dsp;
using NAudio.Wave;

namespace OpenATC.Server.Voice;

/// <summary>Mono samples in the range -1 to 1.</summary>
public sealed record AudioClip(float[] Samples, int SampleRate)
{
    public TimeSpan Duration => TimeSpan.FromSeconds((double)Samples.Length / SampleRate);

    public static AudioClip Join(IReadOnlyList<AudioClip> parts) => new([.. parts.SelectMany(p => p.Samples)], parts[0].SampleRate);

    /// <summary>The contents of a .wav file.</summary>
    public byte[] ToWav()
    {
        var file = new MemoryStream();
        WaveFileWriter.WriteWavFileToStream(file, new RawSourceWaveStream(new MemoryStream(WindowsAudioOutput.ToPcm(this)), new WaveFormat(SampleRate, 16, 1)));
        return file.ToArray();
    }
}

/// <summary>Makes a clean voice sound like an aircraft's AM radio.</summary>
public static class VhfRadioFilter
{
    private const float LowCutHz = 300, HighCutHz = 3000;
    private const float NoiseFloor = 0.012f;
    private const float Peak = 0.9f;

    /// <summary>
    /// A whole transmission: key-up click, carrier hiss, the voice, squelch tail. Each part of the voice is passed on as
    /// soon as it arrives, and the parts join without a seam. Silent if there is no voice at all.
    /// </summary>
    public static IEnumerable<AudioClip> Transmission(IEnumerable<AudioClip> voice, Random? random = null)
    {
        random ??= Random.Shared;
        BiQuadFilter[]? speechBand = null, noiseBand = null;
        float envelope = 0;
        var rate = 0;
        foreach (var part in voice)
        {
            var leadIn = speechBand is null ? part.SampleRate * 120 / 1000 : 0;
            rate = part.SampleRate;
            speechBand ??= VoiceBand(rate);
            noiseBand ??= VoiceBand(rate);

            var speech = BandPass(part.Samples, speechBand);
            Compress(speech, rate, ref envelope);
            var output = Noise(leadIn + speech.Length, noiseBand, random);
            for (var i = 0; i < output.Length; i++) output[i] *= NoiseFloor;
            for (var i = 0; i < speech.Length; i++) output[leadIn + i] += speech[i];
            if (leadIn > 0) AddClick(output, rate);
            yield return new(Limit(output), rate);
        }
        if (noiseBand is null) yield break;

        var hold = rate * 80 / 1000;
        var tail = rate * 40 / 1000;
        var end = Noise(hold + tail, noiseBand, random);
        for (var i = 0; i < hold; i++) end[i] *= NoiseFloor;
        // The carrier drops, and the receiver hisses until its squelch closes.
        for (var i = 0; i < tail; i++) end[hold + i] *= 0.25f * (1 - 0.6f * i / tail);
        yield return new(Limit(end), rate);
    }

    /// <summary>What the pilot hears when nobody answers on the frequency.</summary>
    public static AudioClip Static(int sampleRate, Random? random = null)
    {
        var output = Noise(sampleRate * 600 / 1000, VoiceBand(sampleRate), random ?? Random.Shared);
        var fade = sampleRate * 30 / 1000;
        for (var i = 0; i < output.Length; i++) output[i] *= 0.2f * Math.Min(1, (output.Length - i) / (float)fade);
        AddClick(output, sampleRate);
        return new(Limit(output), sampleRate);
    }

    /// <summary>What the pilot hears when pressing and releasing the transmit button.</summary>
    public static AudioClip Click(int sampleRate)
    {
        // Longer than the click itself, so that no sound device swallows it.
        var output = new float[sampleRate * 60 / 1000];
        AddClick(output, sampleRate);
        return new(Limit(output), sampleRate);
    }

    /// <summary>Two sections each way: about 24 dB per octave outside the voice channel.</summary>
    private static BiQuadFilter[] VoiceBand(int rate) =>
    [
        BiQuadFilter.HighPassFilter(rate, LowCutHz, 0.54f), BiQuadFilter.HighPassFilter(rate, LowCutHz, 1.31f),
        BiQuadFilter.LowPassFilter(rate, HighCutHz, 0.54f), BiQuadFilter.LowPassFilter(rate, HighCutHz, 1.31f),
    ];

    /// <param name="filters">Carry on where the previous part ended.</param>
    private static float[] BandPass(float[] samples, BiQuadFilter[] filters)
    {
        var output = new float[samples.Length];
        for (var i = 0; i < samples.Length; i++)
        {
            var x = samples[i];
            foreach (var filter in filters) x = filter.Transform(x);
            output[i] = x;
        }
        return output;
    }

    /// <summary>Evens out loudness and rounds off the peaks, like a radio's gain control and modulator.</summary>
    private static void Compress(float[] samples, int rate, ref float envelope)
    {
        var loudest = samples.Length == 0 ? 0 : samples.Max(Math.Abs);
        if (loudest < 1e-4f) return;
        var attack = MathF.Exp(-1f / (0.002f * rate));
        var release = MathF.Exp(-1f / (0.080f * rate));
        for (var i = 0; i < samples.Length; i++)
        {
            var x = samples[i] / loudest;
            var level = Math.Abs(x);
            envelope = level + (level > envelope ? attack : release) * (envelope - level);
            // 3:1 above a tenth of full scale; quiet passages are left alone so breaths do not pump up.
            var gain = envelope > 0.1f ? MathF.Pow(envelope / 0.1f, 1 / 3f - 1) : 1;
            samples[i] = 0.8f * MathF.Tanh(3.5f * gain * x);
        }
    }

    private static float[] Noise(int length, BiQuadFilter[] filters, Random random)
    {
        var white = new float[length];
        for (var i = 0; i < length; i++) white[i] = random.NextSingle() * 2 - 1;
        return BandPass(white, filters);
    }

    private static void AddClick(float[] output, int rate)
    {
        var length = Math.Min(rate * 6 / 1000, output.Length);
        for (var i = 0; i < length; i++)
            output[i] += 0.5f * MathF.Exp(-i / (0.0012f * rate)) * MathF.Sin(2 * MathF.PI * 1400 * i / rate);
    }

    private static float[] Limit(float[] samples)
    {
        for (var i = 0; i < samples.Length; i++) samples[i] = Math.Clamp(samples[i], -Peak, Peak);
        return samples;
    }
}
