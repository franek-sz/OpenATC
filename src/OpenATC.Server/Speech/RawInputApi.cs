using System.Runtime.InteropServices;

namespace OpenATC.Server.Speech;

/// <summary>The Windows functions that report buttons of every controller, keyboard and mouse, whichever program is in front.</summary>
internal static class RawInputApi
{
    public const uint WmInputDeviceChange = 0xFE, WmInput = 0xFF, WmClose = 0x10, WmDestroy = 0x02, WmApp = 0x8000;
    public const int DeviceRemoved = 2;

    public const uint TypeMouse = 0, TypeKeyboard = 1, TypeHid = 2;
    public const uint RegisterRemove = 0x1, RegisterInputSink = 0x100, RegisterDeviceNotify = 0x2000;
    public const uint InfoPreparsedData = 0x20000005, InfoDeviceName = 0x20000007, InfoDevice = 0x2000000B;
    public const uint GetInput = 0x10000003;
    /// <summary>Of the header in front of every input: type, size, device, wParam.</summary>
    public const int HeaderSize = 24;
    public const nint MessageOnlyWindow = -3;

    public const ushort GenericPage = 1, ButtonPage = 9;
    public const int HidInput = 0, HidSuccess = 0x00110000;

    [StructLayout(LayoutKind.Sequential)]
    public record struct Registration(ushort Page, ushort Usage, uint Flags, nint Window);

    [StructLayout(LayoutKind.Sequential)]
    public record struct ListedDevice(nint Handle, uint Type);

    [StructLayout(LayoutKind.Sequential)]
    public struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public int X, Y;
    }

    public delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WindowClass
    {
        public uint Size, Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public nint SmallIcon;
    }

    [DllImport("user32", SetLastError = true)]
    public static extern bool RegisterRawInputDevices([In] Registration[] devices, uint count, uint size);
    [DllImport("user32", SetLastError = true)]
    public static extern uint GetRawInputDeviceList([Out] ListedDevice[]? devices, ref uint count, uint size);
    [DllImport("user32", EntryPoint = "GetRawInputDeviceInfoW", SetLastError = true)]
    public static extern uint GetRawInputDeviceInfo(nint device, uint command, [Out] byte[]? data, ref uint size);
    [DllImport("user32", SetLastError = true)]
    public static extern uint GetRawInputData(nint input, uint command, [Out] byte[]? data, ref uint size, uint headerSize);
    [DllImport("user32", EntryPoint = "MapVirtualKeyW")]
    public static extern uint MapVirtualKey(uint code, uint mapping);

    [DllImport("user32", EntryPoint = "RegisterClassExW", SetLastError = true)]
    public static extern ushort RegisterClass(ref WindowClass windowClass);
    [DllImport("user32", EntryPoint = "UnregisterClassW", CharSet = CharSet.Unicode)]
    public static extern bool UnregisterClass(string className, nint instance);
    [DllImport("user32", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint CreateWindow(uint extendedStyle, string className, string title, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32")]
    public static extern bool DestroyWindow(nint window);
    [DllImport("user32", EntryPoint = "DefWindowProcW")]
    public static extern nint DefaultWindowProcedure(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32", EntryPoint = "GetMessageW")]
    public static extern int GetMessage(out Message message, nint window, uint first, uint last);
    [DllImport("user32", EntryPoint = "DispatchMessageW")]
    public static extern nint DispatchMessage(ref Message message);
    [DllImport("user32", EntryPoint = "PostMessageW")]
    public static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32")]
    public static extern void PostQuitMessage(int exitCode);
    [DllImport("kernel32", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    public static extern nint GetModuleHandle(string? name);

    [DllImport("hid")]
    public static extern uint HidP_MaxUsageListLength(int reportType, ushort page, byte[] preparsedData);
    [DllImport("hid")]
    public static extern int HidP_GetUsages(int reportType, ushort page, ushort collection, [Out] ushort[] usages, ref uint count,
        byte[] preparsedData, byte[] report, uint reportLength);
    [DllImport("hid")]
    public static extern bool HidD_GetProductString(nint device, [Out] byte[] name, uint size);
    [DllImport("kernel32", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint OpenDevice(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32")]
    public static extern bool CloseHandle(nint handle);
}
