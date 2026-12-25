using NAudio.CoreAudioApi;

namespace OpenATC.Server.Voice;

/// <summary>Windows sound devices, which the pilot picks by a part of their name.</summary>
internal static class SoundDevices
{
    public static IReadOnlyList<string> Names(DataFlow direction)
    {
        if (!OperatingSystem.IsWindows()) return [];
        using var devices = new MMDeviceEnumerator();
        return [.. devices.EnumerateAudioEndPoints(direction, DeviceState.Active).Select(d => { using (d) return d.FriendlyName; })];
    }

    /// <param name="name">Empty for the Windows default.</param>
    /// <param name="found">False when nothing matches the name, and the default is returned instead.</param>
    public static MMDevice Find(DataFlow direction, string? name, out bool found)
    {
        using var devices = new MMDeviceEnumerator();
        found = true;
        if (!string.IsNullOrWhiteSpace(name))
        {
            MMDevice? match = null;
            foreach (var device in devices.EnumerateAudioEndPoints(direction, DeviceState.Active))
            {
                if (match is null && device.FriendlyName.Contains(name, StringComparison.OrdinalIgnoreCase)) match = device;
                else device.Dispose();
            }
            if (match is not null) return match;
            found = false;
        }
        return devices.GetDefaultAudioEndpoint(direction, Role.Communications);
    }
}
