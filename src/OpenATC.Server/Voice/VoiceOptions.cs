namespace OpenATC.Server.Voice;

/// <summary>Bound from "OpenAtc:Voice" in config/openatc.json.</summary>
public sealed class VoiceOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Part of the name of the sound device ATC plays on, e.g. "Headset". Empty means the Windows default.</summary>
    public string? OutputDevice { get; set; }

    /// <summary>0 to 1.</summary>
    public double Volume { get; set; } = 0.8;

    /// <summary>How fast controllers talk; 1 is the voice's natural pace.</summary>
    public double SpeechRate { get; set; } = 1.0;

    /// <summary>Off means British voices everywhere outside North America.</summary>
    public bool RegionalAccents { get; set; } = true;

    /// <summary>Where scripts/install-voices.ps1 put the voices. Empty means its default folder.</summary>
    public string? VoicesPath { get; set; }

    public string VoicesFolder => !string.IsNullOrWhiteSpace(VoicesPath) ? VoicesPath
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenATC", "voices");
}
