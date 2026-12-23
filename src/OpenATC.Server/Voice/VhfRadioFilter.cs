using NAudio.Dsp;

namespace OpenATC.Server.Voice;

/// <summary>Mono samples in the range -1 to 1.</summary>
public sealed record AudioClip(float[] Samples, int SampleRate)
{
    public TimeSpan Duration => TimeSpan.FromSeconds((double)Samples.Length / SampleRate);
}

/// <summary>Makes a clean voice sound like an aircraft's AM radio.</summary>
public static class VhfRadioFilter
{
    private const float LowCutHz = 300, HighCutHz = 3000;
    private const float NoiseFloor = 0.012f;
    private const float Peak = 0.9f;

    /// <summary>A whole transmission: key-up click, carrier hiss, the voice, squelch tail.</summary>
    public static AudioClip Transmission(AudioClip voice, Random? random = null)
    {
        random ??= Random.Shared;
        var rate = voice.SampleRate;
        var speech = BandPass(voice.Samples, rate);
        Compress(speech, rate);

        var leadIn = rate * 120 / 1000;
        var hold = rate * 80 / 1000;
        var tail = rate * 40 / 1000;
        var carrier = leadIn + speech.Length + hold;
        var output = new float[carrier + tail];

        var noise = Noise(output.Length, rate, random);
        for (var i = 0; i < carrier; i++) output[i] = noise[i] * NoiseFloor;
        for (var i = 0; i < speech.Length; i++) output[leadIn + i] += speech[i];
        // The carrier drops, and the receiver hisses until its squelch closes.
        for (var i = 0; i < tail; i++) output[carrier + i] = noise[carrier + i] * 0.25f * (1 - 0.6f * i / tail);
        AddClick(output, 0, rate);

        return new(Limit(output), rate);
    }

    /// <summary>What the pilot hears when nobody answers on the frequency.</summary>
    public static AudioClip Static(int sampleRate, Random? random = null)
    {
        var output = Noise(sampleRate * 600 / 1000, sampleRate, random ?? Random.Shared);
        var fade = sampleRate * 30 / 1000;
        for (var i = 0; i < output.Length; i++) output[i] *= 0.2f * Math.Min(1, (output.Length - i) / (float)fade);
        AddClick(output, 0, sampleRate);
        return new(Limit(output), sampleRate);
    }

    private static float[] BandPass(float[] samples, int rate)
    {
        // Two sections each way: about 24 dB per octave outside the voice channel.
        BiQuadFilter[] filters =
        [
            BiQuadFilter.HighPassFilter(rate, LowCutHz, 0.54f), BiQuadFilter.HighPassFilter(rate, LowCutHz, 1.31f),
            BiQuadFilter.LowPassFilter(rate, HighCutHz, 0.54f), BiQuadFilter.LowPassFilter(rate, HighCutHz, 1.31f),
        ];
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
    private static void Compress(float[] samples, int rate)
    {
        var loudest = samples.Length == 0 ? 0 : samples.Max(Math.Abs);
        if (loudest < 1e-4f) return;
        var attack = MathF.Exp(-1f / (0.002f * rate));
        var release = MathF.Exp(-1f / (0.080f * rate));
        float envelope = 0;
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

    private static float[] Noise(int length, int rate, Random random)
    {
        var white = new float[length];
        for (var i = 0; i < length; i++) white[i] = random.NextSingle() * 2 - 1;
        return BandPass(white, rate);
    }

    private static void AddClick(float[] output, int start, int rate)
    {
        var length = Math.Min(rate * 6 / 1000, output.Length - start);
        for (var i = 0; i < length; i++)
            output[start + i] += 0.5f * MathF.Exp(-i / (0.0012f * rate)) * MathF.Sin(2 * MathF.PI * 1400 * i / rate);
    }

    private static float[] Limit(float[] samples)
    {
        for (var i = 0; i < samples.Length; i++) samples[i] = Math.Clamp(samples[i], -Peak, Peak);
        return samples;
    }
}
