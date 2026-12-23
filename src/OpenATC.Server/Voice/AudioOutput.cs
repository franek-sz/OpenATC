using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace OpenATC.Server.Voice;

public interface IAudioOutput
{
    IReadOnlyList<string> Devices { get; }

    /// <summary>Plays the parts back to back, starting with the first one while the rest are still being made.</summary>
    /// <returns>Completes when everything has been heard.</returns>
    Task PlayAsync(IAsyncEnumerable<AudioClip> parts, CancellationToken cancellationToken);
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

    public async Task PlayAsync(IAsyncEnumerable<AudioClip> parts, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows()) return;
        await using var source = parts.GetAsyncEnumerator(cancellationToken);
        if (!await source.MoveNextAsync()) return;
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
            var volume = Math.Clamp(options.Voice.Volume, 0, 1);
            var queue = new QueuedWave(source.Current.SampleRate);
            var duration = queue.Add(source.Current, volume);
            player.Init(queue);
            player.Play();
            using var stop = cancellationToken.Register(player.Stop);
            while (await source.MoveNextAsync()) duration += queue.Add(source.Current, volume);
            queue.Complete();
            // A device that disappears does not always say so.
            await finished.Task.WaitAsync(duration + TimeSpan.FromSeconds(3), CancellationToken.None);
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

/// <summary>Sound that is still being added to while it plays. Silent when the next part is late, and ends after the last one.</summary>
internal sealed class QueuedWave(int sampleRate) : IWaveProvider
{
    private readonly ConcurrentQueue<byte[]> _parts = new();
    private volatile bool _complete;
    private byte[] _current = [];
    private int _position;

    public WaveFormat WaveFormat { get; } = new(sampleRate, 16, 1);

    /// <returns>How long the part takes to play.</returns>
    public TimeSpan Add(AudioClip part, double volume)
    {
        _parts.Enqueue(WindowsAudioOutput.ToPcm(part, volume));
        return part.Duration;
    }

    public void Complete() => _complete = true;

    public int Read(byte[] buffer, int offset, int count)
    {
        var read = 0;
        while (read < count)
        {
            if (_position == _current.Length)
            {
                // Asked before looking at the queue: a part added in between must not be taken for the end.
                var complete = _complete;
                if (_parts.TryDequeue(out var next)) (_current, _position) = (next, 0);
                else if (complete) return read;
                else
                {
                    Array.Clear(buffer, offset + read, count - read);
                    return count;
                }
            }
            var length = Math.Min(count - read, _current.Length - _position);
            Array.Copy(_current, _position, buffer, offset + read, length);
            _position += length;
            read += length;
        }
        return read;
    }
}
