using NAudio.Wave;
using OpenATC.Server.Services;

namespace OpenATC.Server.Voice;

/// <param name="Airport">Decides accent and phraseology. Omit to use the current flight's.</param>
public sealed record VoiceSample(string Text, ControllerRole? Role = null, string? Airport = null, string? Callsign = null);

/// <summary>For trying voices out without a flight; see start-openatc.ps1 -TestVoice.</summary>
public static class VoiceEndpoints
{
    public static void MapVoice(this WebApplication app)
    {
        app.MapGet("/voice", (IEnumerable<ITtsProvider> engines, IAudioOutput output, OpenAtcOptions options) => new
        {
            Engines = engines.ToDictionary(e => e.Name, e => e.InstalledVoices),
            options.Voice.VoicesFolder,
            options.Voice.OutputDevice,
            output.Devices,
        });
        app.MapPost("/voice/say", async (VoiceSample sample, RadioVoice voice, CancellationToken cancellationToken) =>
            await voice.SpeakAsync(sample.Text, For(sample, voice), cancellationToken) ? Results.Ok() : Results.Problem("No voice is installed."));
        app.MapPost("/voice/render", (VoiceSample sample, RadioVoice voice) =>
        {
            var parts = voice.Render(sample.Text, For(sample, voice)).ToList();
            if (parts.Count == 0) return Results.Problem("No voice is installed.");
            var clip = AudioClip.Join(parts);
            var file = new MemoryStream();
            WaveFileWriter.WriteWavFileToStream(file, new RawSourceWaveStream(new MemoryStream(WindowsAudioOutput.ToPcm(clip)), new WaveFormat(clip.SampleRate, 16, 1)));
            return Results.Bytes(file.ToArray(), "audio/wav");
        });
    }

    private static Speaker For(VoiceSample sample, RadioVoice voice)
    {
        var current = voice.CurrentSpeaker();
        return current with
        {
            Role = sample.Role ?? current.Role,
            Airport = sample.Airport ?? current.Airport,
            Style = sample.Airport is null ? current.Style : Region.FromAirport(sample.Airport),
            Callsign = sample.Callsign ?? current.Callsign,
        };
    }
}
