namespace OpenATC.Server.Speech;

/// <summary>Names for Windows virtual key codes in the config file, e.g. "RightCtrl", "F13" or "Mouse4".</summary>
internal static class KeyNames
{
    public const int MiddleMouse = 0x04, Mouse4 = 0x05, Mouse5 = 0x06;

    private static readonly Dictionary<int, string> Special = new()
    {
        [MiddleMouse] = "Mouse3", [Mouse4] = "Mouse4", [Mouse5] = "Mouse5",
        [0x14] = "CapsLock", [0x90] = "NumLock", [0x91] = "ScrollLock",
        [0xA0] = "LeftShift", [0xA1] = "RightShift", [0xA2] = "LeftCtrl", [0xA3] = "RightCtrl", [0xA4] = "LeftAlt", [0xA5] = "RightAlt",
    };

    public static string Of(int key) => Special.GetValueOrDefault(key) ?? Enum.GetName((ConsoleKey)key) ?? $"Key{key}";

    /// <summary>Null for a name that means nothing.</summary>
    public static int? Parse(string? name) => string.IsNullOrWhiteSpace(name) ? null
        : Enumerable.Range(1, 254).Cast<int?>().FirstOrDefault(key => Of(key!.Value).Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool IsMouse(int key) => key is >= MiddleMouse and <= Mouse5;
}
