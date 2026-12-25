using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using static OpenATC.Server.Speech.RawInputApi;

namespace OpenATC.Server.Speech;

/// <summary>Notices the pilot's push-to-talk button, also while the simulator is in front.</summary>
public interface IButtonWatcher
{
    /// <summary>Connected flight controllers.</summary>
    IReadOnlyList<string> Controllers { get; }

    /// <summary>Raised for the bound button only. Handlers must return at once.</summary>
    event Action? Pressed;
    event Action? Released;

    void Use(PttBinding binding);

    /// <summary>Waits for the pilot to press the button to bind, and uses that one from then on.</summary>
    /// <returns>Null when Escape was pressed.</returns>
    Task<PttBinding?> CaptureAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Uses Windows Raw Input, which delivers every change without polling. Keyboard and mouse are listened to only
/// while one of their keys is bound or being chosen.
/// </summary>
public sealed partial class RawInputButtons(ILogger<RawInputButtons> logger) : IButtonWatcher, IDisposable
{
    private static readonly (ushort Page, ushort Usage)[] ControllerUsages = [(GenericPage, 4), (GenericPage, 5), (GenericPage, 8)];
    private static readonly (ushort Page, ushort Usage) Keyboard = (GenericPage, 6), Mouse = (GenericPage, 2);

    private readonly Lock _lock = new();
    private PttBinding _binding = new();
    private int? _boundKey;
    private TaskCompletionSource<PttBinding?>? _capture;
    private Thread? _thread;
    private nint _window;
    private bool _disposed;

    // Used by the window's thread only.
    private readonly HashSet<(ushort Page, ushort Usage)> _registered = [];
    private readonly Dictionary<nint, Controller?> _controllers = [];
    private readonly HashSet<int> _keysDown = [];
    private WindowProcedure? _procedure;
    private volatile bool _down;

    public event Action? Pressed;
    public event Action? Released;

    private sealed record Controller(string Id, string Name, byte[] PreparsedData, ushort[] Buffer)
    {
        /// <summary>By report number: some controllers spread their buttons over several reports.</summary>
        public Dictionary<byte, HashSet<int>> Down { get; } = [];
    }

    public IReadOnlyList<string> Controllers
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return [];
            uint count = 0;
            var size = (uint)Marshal.SizeOf<ListedDevice>();
            GetRawInputDeviceList(null, ref count, size);
            var devices = new ListedDevice[count];
            var listed = GetRawInputDeviceList(devices, ref count, size);
            if (listed == uint.MaxValue) return [];
            return [.. devices.Take((int)listed).Where(d => d.Type == TypeHid).Select(d => Describe(d.Handle)?.Name).OfType<string>().Order()];
        }
    }

    public void Use(PttBinding binding)
    {
        LetGo();
        lock (_lock)
        {
            _binding = binding;
            _boundKey = binding.Kind == PttKind.Key ? KeyNames.Parse(binding.Key) : null;
            if (binding.Kind == PttKind.Key && _boundKey is null)
                logger.LogWarning("There is no key called \"{Key}\". Bind it again under Mic & PTT in the Radio Web UI", binding.Key);
        }
        Refresh();
    }

    public async Task<PttBinding?> CaptureAsync(CancellationToken cancellationToken)
    {
        LetGo();
        var capture = new TaskCompletionSource<PttBinding?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            // Only the latest request can still be on the pilot's screen.
            _capture?.TrySetCanceled(CancellationToken.None);
            _capture = capture;
        }
        Refresh();
        try
        {
            return await capture.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            lock (_lock)
                if (_capture == capture) _capture = null;
            Refresh();
        }
    }

    /// <summary>The button may be about to stop counting while it is still held.</summary>
    private void LetGo()
    {
        if (!_down) return;
        _down = false;
        Released?.Invoke();
    }

    /// <summary>
    /// Runs on the window's thread, between two inputs. So the press that chose the button is already known and does not
    /// count as talking, and its release is not missed.
    /// </summary>
    private void Choose(TaskCompletionSource<PttBinding?> capture, PttBinding? chosen)
    {
        lock (_lock)
        {
            if (!capture.TrySetResult(chosen) || chosen is null) return;
            _binding = chosen;
            _boundKey = KeyNames.Parse(chosen.Key);
        }
    }

    /// <summary>Has the window listen to what is needed now. It is only created once something is.</summary>
    private void Refresh()
    {
        if (!OperatingSystem.IsWindows()) return;
        lock (_lock)
        {
            if (_disposed) return;
            if (_thread is null)
            {
                if (_binding.Kind == PttKind.None && _capture is null) return;
                var ready = new TaskCompletionSource<nint>();
                _thread = new Thread(() => RunWindow(ready)) { IsBackground = true, Name = "Push-to-talk buttons" };
                _thread.Start();
                try
                {
                    _window = ready.Task.GetAwaiter().GetResult();
                }
                catch (Win32Exception e)
                {
                    logger.LogError(e, "Push-to-talk buttons cannot be watched");
                }
            }
            if (_window != 0) PostMessage(_window, WmApp, 0, 0);
        }
    }

    private void RunWindow(TaskCompletionSource<nint> ready)
    {
        var name = $"OpenATC.Buttons.{Guid.NewGuid():N}";
        var instance = GetModuleHandle(null);
        _procedure = Procedure;
        var windowClass = new WindowClass
        {
            Size = (uint)Marshal.SizeOf<WindowClass>(), Procedure = Marshal.GetFunctionPointerForDelegate(_procedure), Instance = instance, ClassName = name,
        };
        var window = RegisterClass(ref windowClass) == 0 ? 0 : CreateWindow(0, name, "", 0, 0, 0, 0, 0, MessageOnlyWindow, 0, instance, 0);
        if (window == 0)
        {
            ready.SetException(new Win32Exception());
            return;
        }
        ready.SetResult(window);
        while (GetMessage(out var message, 0, 0, 0) > 0) DispatchMessage(ref message);
        UnregisterClass(name, instance);
    }

    private nint Procedure(nint window, uint message, nint wParam, nint lParam)
    {
        try
        {
            switch (message)
            {
                case WmInput: Read(lParam); break;
                case WmInputDeviceChange when wParam == DeviceRemoved: Forget(lParam); break;
                case WmApp: Register(window); break;
                case WmClose: DestroyWindow(window); return 0;
                case WmDestroy: PostQuitMessage(0); return 0;
            }
        }
        catch (Exception e)
        {
            // Must not reach Windows, which would end the whole program.
            logger.LogError(e, "A button press could not be read");
        }
        return DefaultWindowProcedure(window, message, wParam, lParam);
    }

    private void Register(nint window)
    {
        HashSet<(ushort Page, ushort Usage)> wanted = [];
        lock (_lock)
        {
            if (_capture is not null || _binding.Kind == PttKind.Joystick) wanted.UnionWith(ControllerUsages);
            if (_capture is not null || _boundKey is { } key && !KeyNames.IsMouse(key)) wanted.Add(Keyboard);
            if (_capture is not null || _boundKey is { } button && KeyNames.IsMouse(button)) wanted.Add(Mouse);
        }
        if (!wanted.Contains(Keyboard)) _keysDown.RemoveWhere(k => !KeyNames.IsMouse(k));
        if (!wanted.Contains(Mouse)) _keysDown.RemoveWhere(KeyNames.IsMouse);
        Registration[] changes =
        [
            .. wanted.Except(_registered).Select(u => new Registration(u.Page, u.Usage, RegisterInputSink | RegisterDeviceNotify, window)),
            .. _registered.Except(wanted).Select(u => new Registration(u.Page, u.Usage, RegisterRemove, 0)),
        ];
        if (changes.Length == 0) return;
        if (!RegisterRawInputDevices(changes, (uint)changes.Length, (uint)Marshal.SizeOf<Registration>())) throw new Win32Exception();
        _registered.Clear();
        _registered.UnionWith(wanted);
    }

    private void Read(nint handle)
    {
        uint size = 0;
        GetRawInputData(handle, GetInput, null, ref size, HeaderSize);
        var input = new byte[size];
        if (size < HeaderSize || GetRawInputData(handle, GetInput, input, ref size, HeaderSize) == uint.MaxValue) return;
        var device = (nint)BinaryPrimitives.ReadInt64LittleEndian(input.AsSpan(8));
        var data = input.AsSpan(HeaderSize);
        switch (BinaryPrimitives.ReadUInt32LittleEndian(input))
        {
            case TypeKeyboard: ReadKey(data); break;
            case TypeMouse: ReadMouse(data); break;
            case TypeHid: ReadController(device, data); break;
        }
    }

    private void ReadKey(ReadOnlySpan<byte> data)
    {
        var scanCode = BinaryPrimitives.ReadUInt16LittleEndian(data);
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        int key = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
        if (key is 0 or >= 255) return;
        var extended = (flags & 2) != 0;
        key = key switch
        {
            0x10 => MapVirtualKey(scanCode, 3) == 0xA1 ? 0xA1 : 0xA0,
            0x11 => extended ? 0xA3 : 0xA2,
            0x12 => extended ? 0xA5 : 0xA4,
            _ => key,
        };
        KeyChanged(key, down: (flags & 1) == 0);
    }

    private void ReadMouse(ReadOnlySpan<byte> data)
    {
        var buttons = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        if ((buttons & 0x010) != 0) KeyChanged(KeyNames.MiddleMouse, true);
        if ((buttons & 0x020) != 0) KeyChanged(KeyNames.MiddleMouse, false);
        if ((buttons & 0x040) != 0) KeyChanged(KeyNames.Mouse4, true);
        if ((buttons & 0x080) != 0) KeyChanged(KeyNames.Mouse4, false);
        if ((buttons & 0x100) != 0) KeyChanged(KeyNames.Mouse5, true);
        if ((buttons & 0x200) != 0) KeyChanged(KeyNames.Mouse5, false);
    }

    private void KeyChanged(int key, bool down)
    {
        // A held key repeats.
        if (!(down ? _keysDown.Add(key) : _keysDown.Remove(key))) return;
        if (CurrentCapture() is { } capture)
        {
            // Enter and space press the buttons of the page that asked, so they cannot be told apart from an answer.
            if (!down || key is (int)ConsoleKey.Enter or (int)ConsoleKey.Spacebar) return;
            Choose(capture, key == (int)ConsoleKey.Escape ? null : new() { Kind = PttKind.Key, Key = KeyNames.Of(key) });
        }
        else if (key == _boundKey) Changed(down);
    }

    private void ReadController(nint device, ReadOnlySpan<byte> data)
    {
        if (!_controllers.TryGetValue(device, out var controller)) _controllers[device] = controller = Describe(device);
        if (controller is null) return;
        var binding = _binding;
        var capture = CurrentCapture();
        // Controllers report every movement of every axis, so the others are not looked at any closer.
        if (capture is null && (binding.Kind != PttKind.Joystick || binding.DeviceId != controller.Id)) return;

        var length = BinaryPrimitives.ReadInt32LittleEndian(data);
        var count = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        for (var i = 0; i < count; i++)
        {
            var report = data.Slice(8 + i * length, length).ToArray();
            var pressed = (uint)controller.Buffer.Length;
            if (HidP_GetUsages(HidInput, ButtonPage, 0, controller.Buffer, ref pressed, controller.PreparsedData, report, (uint)length) != HidSuccess) continue;
            var now = controller.Buffer.Take((int)pressed).Select(b => (int)b).ToHashSet();
            var known = controller.Down.TryGetValue(report[0], out var before);
            controller.Down[report[0]] = now;
            if (capture is not null)
            {
                // Throttles have switches that are always on, so only a change says which button the pilot means.
                // One pressed before the first report shows itself when it is let go.
                if (known && now.Except(before!).Concat(before!.Except(now)).Cast<int?>().FirstOrDefault() is { } button)
                {
                    Choose(capture, new() { Kind = PttKind.Joystick, DeviceId = controller.Id, DeviceName = controller.Name, Button = button });
                    capture = null;
                    binding = _binding;
                }
            }
            else if (now.Contains(binding.Button) != (known && before!.Contains(binding.Button))) Changed(now.Contains(binding.Button));
        }
    }

    private void Changed(bool down)
    {
        if (_down == down) return;
        _down = down;
        (down ? Pressed : Released)?.Invoke();
    }

    private TaskCompletionSource<PttBinding?>? CurrentCapture()
    {
        lock (_lock) return _capture is { Task.IsCompleted: false } capture ? capture : null;
    }

    private void Forget(nint device)
    {
        // Unplugged while talking.
        if (_controllers.Remove(device, out var controller) && _binding.Kind == PttKind.Joystick && controller?.Id == _binding.DeviceId) Changed(false);
    }

    /// <summary>Null for anything that is not a flight controller or has no buttons.</summary>
    private static Controller? Describe(nint device)
    {
        var info = new byte[32];
        BinaryPrimitives.WriteInt32LittleEndian(info, info.Length);
        var size = (uint)info.Length;
        if (GetRawInputDeviceInfo(device, InfoDevice, info, ref size) is 0 or uint.MaxValue) return null;
        var usage = (BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(20)), BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(22)));
        if (BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(4)) != TypeHid || !ControllerUsages.Contains(usage)) return null;

        size = 0;
        GetRawInputDeviceInfo(device, InfoDeviceName, null, ref size);
        // This one is counted in characters.
        var characters = new byte[size * 2];
        if (GetRawInputDeviceInfo(device, InfoDeviceName, characters, ref size) is 0 or uint.MaxValue) return null;
        var path = Encoding.Unicode.GetString(characters).TrimEnd('\0');

        size = 0;
        GetRawInputDeviceInfo(device, InfoPreparsedData, null, ref size);
        var preparsed = new byte[size];
        if (size == 0 || GetRawInputDeviceInfo(device, InfoPreparsedData, preparsed, ref size) is 0 or uint.MaxValue) return null;
        if (HidP_MaxUsageListLength(HidInput, ButtonPage, preparsed) is not (> 0 and var buttons)) return null;

        var id = HardwareId().Match(path) is { Success: true } match ? match.Value.ToUpperInvariant() : path;
        return new(id, ProductName(path) ?? $"Controller {id}", preparsed, new ushort[buttons]);
    }

    private static string? ProductName(string path)
    {
        // No access rights are needed to ask for the name, so it works while the simulator uses the controller.
        var file = OpenDevice(path, 0, 3, 0, 3, 0, 0);
        if (file == -1) return null;
        try
        {
            var name = new byte[254];
            return HidD_GetProductString(file, name, (uint)name.Length)
                && Encoding.Unicode.GetString(name).Split('\0')[0].Trim() is { Length: > 0 } text ? text : null;
        }
        finally
        {
            CloseHandle(file);
        }
    }

    /// <summary>Maker, product and part of the device, but not the USB port that follows them.</summary>
    [GeneratedRegex("VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(&MI_[0-9A-F]+)?(&COL[0-9A-F]+)?", RegexOptions.IgnoreCase)]
    private static partial Regex HardwareId();

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _capture?.TrySetCanceled();
            if (_window != 0) PostMessage(_window, WmClose, 0, 0);
        }
        _thread?.Join(TimeSpan.FromSeconds(2));
    }
}
