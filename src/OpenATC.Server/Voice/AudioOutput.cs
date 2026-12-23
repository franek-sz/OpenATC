using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace OpenATC.Server.Voice;

public interface IAudioOutput
{
    IReadOnlyList<string> Devices { get; }

    /// <summary>Completes when the clip has been heard.</summary>
    Task PlayAsync(AudioClip clip, CancellationToken cancellationToken);
}

/// <summary>Plays on one chosen Windows sound device, so ATC can go to the headset while the simulator stays on the speakers.</summary>
public sealed class WindowsAudioOutput(OpenAtcOptions options, ILogger<WindowsAudioOutput> logger) : IAudioOutput
{
    private bool _warnedAboutDevice;

    public IReadOnlyList<string> Devices
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return [];
            using var devices = new MMDeviceEnumerator();
            return [.. devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Select(d => { using (d) return d.FriendlyName; })];
        }
    }

    public async Task PlayAsync(AudioClip clip, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            // Looked up every time: a headset can be plugged in or out during a flight.
            using var device = FindDevice();
            using var player = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, latency: 100);
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            player.PlaybackStopped += (_, e) =>
            {
                if (e.Exception is null) finished.TrySetResult();
                else finished.TrySetException(e.Exception);
            };
            player.Init(new RawSourceWaveStream(new MemoryStream(ToPcm(clip, Math.Clamp(options.Voice.Volume, 0, 1))), new WaveFormat(clip.SampleRate, 16, 1)));
            player.Play();
            using var stop = cancellationToken.Register(player.Stop);
            // A device that disappears does not always say so.
            await finished.Task.WaitAsync(clip.Duration + TimeSpan.FromSeconds(3), CancellationToken.None);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or TimeoutException)
        {
            logger.LogWarning("ATC audio could not be played: {Message}", e.Message);
        }
    }

    private MMDevice FindDevice()
    {
        using var devices = new MMDeviceEnumerator();
        if (!string.IsNullOrWhiteSpace(options.Voice.OutputDevice))
        {
            MMDevice? match = null;
            foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                if (match is null && device.FriendlyName.Contains(options.Voice.OutputDevice, StringComparison.OrdinalIgnoreCase)) match = device;
                else device.Dispose();
            }
            if (match is not null)
            {
                _warnedAboutDevice = false;
                return match;
            }
            if (!_warnedAboutDevice) logger.LogWarning("No sound device matches \"{Device}\"; ATC plays on the Windows default", options.Voice.OutputDevice);
            _warnedAboutDevice = true;
        }
        return devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications);
    }

    public static byte[] ToPcm(AudioClip clip, double volume = 1)
    {
        var bytes = new byte[clip.Samples.Length * 2];
        for (var i = 0; i < clip.Samples.Length; i++)
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), (short)(Math.Clamp(clip.Samples[i] * volume, -1, 1) * short.MaxValue));
        return bytes;
    }
}
