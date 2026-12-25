using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using OpenATC.Server.Voice;

namespace OpenATC.Server.Speech;

public interface IMicrophone
{
    IReadOnlyList<string> Devices { get; }

    /// <summary>
    /// Keeps the chosen microphone open between calls, so that a call includes the moment before the button was pressed.
    /// Off closes it. Call it again after another microphone is chosen.
    /// </summary>
    void KeepWarm(bool warm);

    /// <summary>Records until the button is released.</summary>
    /// <param name="heard">Called with the loudest sample, 0 to 1, of every short piece as it arrives. The first call means that recording has begun.</param>
    /// <exception cref="SpeechException">The microphone cannot be used.</exception>
    Task<AudioClip> RecordAsync(Action<float> heard, CancellationToken released);
}

/// <summary>
/// What a microphone delivers: a recording while the pilot talks, and otherwise only the last quarter of a second,
/// which is where a call begins when someone speaks and presses at the same time.
/// </summary>
internal sealed class RecordingBuffer(int sampleRate)
{
    private readonly int _kept = sampleRate / 4;
    private readonly Lock _lock = new();
    private readonly List<float> _samples = new(sampleRate * 10);
    private Action<float>? _heard;

    public void Add(ReadOnlySpan<short> sound)
    {
        if (sound.IsEmpty) return;
        var loudest = 0f;
        Action<float>? heard;
        lock (_lock)
        {
            foreach (var value in sound)
            {
                var sample = value / 32768f;
                _samples.Add(sample);
                loudest = Math.Max(loudest, Math.Abs(sample));
            }
            heard = _heard;
            if (heard is null && _samples.Count > _kept) _samples.RemoveRange(0, _samples.Count - _kept);
        }
        heard?.Invoke(loudest);
    }

    public void Begin(Action<float> heard)
    {
        lock (_lock) _heard = heard;
    }

    public AudioClip End()
    {
        lock (_lock)
        {
            _heard = null;
            var clip = new AudioClip([.. _samples], sampleRate);
            _samples.Clear();
            return clip;
        }
    }
}

/// <summary>
/// Normally opened only while the pilot talks: it takes a twentieth of a second, and an open microphone lowers the sound of
/// wireless headsets.
/// </summary>
public sealed class WindowsMicrophone(OpenAtcOptions options, ILogger<WindowsMicrophone> logger) : IMicrophone, IDisposable
{
    /// <summary>What speech models work with. Windows converts to it.</summary>
    private const int SampleRate = 16000;

    private readonly Lock _lock = new();
    private bool _keepWarm;
    private Session? _warm;

    /// <summary>One opened microphone.</summary>
    private sealed class Session : IDisposable
    {
        private readonly MMDevice _device;
        private readonly WasapiCapture _capture;
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly RecordingBuffer _buffer = new(SampleRate);

        public Session(MMDevice device)
        {
            _device = device;
            DeviceId = device.ID;
            _capture = new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 50) { WaveFormat = new WaveFormat(SampleRate, 16, 1) };
            _capture.DataAvailable += (_, data) => _buffer.Add(MemoryMarshal.Cast<byte, short>(data.Buffer.AsSpan(0, data.BytesRecorded)));
            _capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception is null) _ended.TrySetResult();
                else _ended.TrySetException(e.Exception);
            };
        }

        public string DeviceId { get; }

        /// <summary>Unplugged, or otherwise given up by Windows.</summary>
        public bool Ended => _ended.Task.IsCompleted;

        public void Open() => _capture.StartRecording();

        public async Task<AudioClip> RecordAsync(Action<float> heard, CancellationToken released)
        {
            _buffer.Begin(heard);
            await Task.WhenAny(_ended.Task, Task.Delay(Timeout.Infinite, released));
            var clip = _buffer.End();
            if (_ended.Task.IsFaulted) await _ended.Task;
            return clip;
        }

        public void Dispose()
        {
            _capture.StopRecording();
            _capture.Dispose();
            _device.Dispose();
            // Nobody may be waiting for it.
            _ = _ended.Task.Exception;
        }
    }

    public IReadOnlyList<string> Devices => SoundDevices.Names(DataFlow.Capture);

    public void KeepWarm(bool warm)
    {
        lock (_lock)
        {
            _keepWarm = warm;
            Refresh();
        }
    }

    /// <summary>Makes the open microphone the one it should be now, if any: another one can be chosen, or plugged in or out.</summary>
    private void Refresh()
    {
        if (!OperatingSystem.IsWindows()) return;
        MMDevice? device = null;
        try
        {
            if (_keepWarm)
            {
                device = FindDevice();
                if (_warm is { Ended: false } && _warm.DeviceId == device.ID)
                {
                    device.Dispose();
                    return;
                }
            }
            _warm?.Dispose();
            _warm = null;
            if (device is null) return;
            var session = new Session(device);
            session.Open();
            _warm = session;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Not a problem yet: the next call opens it again and tells the pilot if that fails.
            logger.LogWarning("The microphone cannot be kept open: {Message}", e.Message);
            device?.Dispose();
        }
    }

    private MMDevice FindDevice()
    {
        var device = SoundDevices.Find(DataFlow.Capture, options.Stt.InputDevice, out var found);
        if (!found) logger.LogWarning("No microphone matches \"{Device}\"; using the Windows default", options.Stt.InputDevice);
        return device;
    }

    public async Task<AudioClip> RecordAsync(Action<float> heard, CancellationToken released)
    {
        if (!OperatingSystem.IsWindows()) throw new SpeechException("The microphone works on Windows only.");
        Session? warm;
        lock (_lock) warm = _warm is { Ended: false } ? _warm : null;
        try
        {
            if (warm is not null) return await warm.RecordAsync(heard, released);
            using var session = new Session(FindDevice());
            // Before opening, so that nothing it delivers is thrown away.
            var recording = session.RecordAsync(heard, released);
            session.Open();
            return await recording;
        }
        catch (UnauthorizedAccessException e)
        {
            throw new SpeechException("Windows does not let OpenATC use the microphone. Allow desktop apps under Settings > Privacy & security > Microphone.", e);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            logger.LogWarning("The microphone failed: {Message}", e.Message);
            throw new SpeechException("The microphone cannot be used. Check that it is connected, or pick another one under Mic & PTT.", e);
        }
        finally
        {
            // After the call, when the time it takes to look does not matter.
            lock (_lock)
                if (_keepWarm) Refresh();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _keepWarm = false;
            _warm?.Dispose();
            _warm = null;
        }
    }
}
