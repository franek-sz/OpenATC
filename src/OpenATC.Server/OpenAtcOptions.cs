using OpenATC.Server.Services;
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

    /// <summary>OpenCode server that receives ATC-initiated calls. Set by the launcher; empty turns them off.</summary>
    public string? OpenCodeUrl { get; set; }

    /// <summary>Folder the ATC chat runs in, used to find the pilot's session.</summary>
    public string? OpenCodeDirectory { get; set; }

    /// <summary>How long a missed handoff goes unmentioned before the old controller reminds the pilot once. 0 means never.</summary>
    public int MissedHandoffReminderSeconds { get; set; } = 120;

    /// <summary>Phraseology used until ATC knows which airport the flight is at.</summary>
    public PhraseologyStyle DefaultRegion { get; set; } = PhraseologyStyle.ICAO;

    public VoiceOptions Voice { get; set; } = new();
}
