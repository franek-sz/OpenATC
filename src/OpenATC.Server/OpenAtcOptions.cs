using OpenATC.Server.Radio;
using OpenATC.Server.Services;
using OpenATC.Server.Speech;
using OpenATC.Server.Voice;

namespace OpenATC.Server;

public enum SimMode { Live, Mock }

/// <summary>Bound from the "OpenAtc" section of config/openatc.json.</summary>
public sealed class OpenAtcOptions
{
    public const string Section = "OpenAtc";

    public string Url { get; set; } = "http://127.0.0.1:5210";

    public SimMode Mode { get; set; } = SimMode.Live;

    /// <summary>Path to a 64-bit SimConnect.dll. Empty means: look in the MSFS SDK locations.</summary>
    public string? SimConnectDllPath { get; set; }

    /// <summary>How far the dialed frequency may be from the assigned one.</summary>
    public int FrequencyToleranceKhz { get; set; } = 5;

    /// <summary>SimBrief username whose latest flight plan is loaded. Can also be given in the chat.</summary>
    public string? SimBriefUsername { get; set; }

    /// <summary>
    /// The pilot flies with the Radio Web UI, so this service answers calls and speaks first by itself.
    /// Set by start-radio.bat; off leaves that to the chat client on /mcp.
    /// </summary>
    public bool Web { get; set; }

    public BrainOptions Brain { get; set; } = new();

    /// <summary>The OpenCode server that hears ATC-initiated calls, or answers for the Radio Web UI. Set by the launcher.</summary>
    public string? OpenCodeUrl { get; set; }

    /// <summary>Folder the ATC chat runs in, used to find the pilot's session.</summary>
    public string? OpenCodeDirectory { get; set; }

    /// <summary>How long a missed handoff goes unmentioned before the old controller reminds the pilot once. 0 means never.</summary>
    public int MissedHandoffReminderSeconds { get; set; } = 120;

    /// <summary>Phraseology used until ATC knows which airport the flight is at.</summary>
    public PhraseologyStyle DefaultRegion { get; set; } = PhraseologyStyle.ICAO;

    /// <summary>The pilot chats in OpenCode itself, so its replies are listened to.</summary>
    public bool ListensToOpenCode => !Web && !string.IsNullOrWhiteSpace(OpenCodeUrl);

    public VoiceOptions Voice { get; set; } = new();
    public SttOptions Stt { get; set; } = new();
}
