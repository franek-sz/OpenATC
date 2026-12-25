using System.Text.Json.Serialization;
using OpenATC.Server.Radio;
using OpenATC.Server.Voice;

namespace OpenATC.Server.Speech;

/// <summary>Talking to ATC. Bound from "OpenAtc:Stt" in config/openatc.json, where the Radio Web UI also saves the pilot's choices.</summary>
public sealed class SttOptions
{
    public bool Enabled { get; set; } = true;

    public SttProvider Provider { get; set; }

    /// <summary>The service to use when <see cref="Provider"/> says so.</summary>
    public EndpointOptions Api { get; set; } = new() { BaseUrl = "https://api.openai.com/v1" };

    /// <summary>Part of the folder name of an installed model. Empty takes the best one that is installed.</summary>
    public string? Model { get; set; }

    /// <summary>Where scripts/install-stt.ps1 put the models. Empty means its default folder.</summary>
    public string? ModelsPath { get; set; }

    /// <summary>Processor threads for understanding speech. 0 picks 2 to 4 by the size of the processor.</summary>
    public int Threads { get; set; }

    /// <summary>Part of the name of the microphone, e.g. "Headset". Empty means the Windows default for communication.</summary>
    public string? InputDevice { get; set; }

    /// <summary>Keeps the microphone open between calls, so that the first word is complete even if it is said while pressing the button.</summary>
    public bool KeepMicWarm { get; set; }

    /// <summary>
    /// How strongly Parakeet models are drawn to the names and terms of the flight. 0 turns it off. In tests with accented
    /// speech, 1 got the most right, and from 1.5 on words appeared that nobody had said.
    /// </summary>
    public double HotwordsScore { get; set; } = 1;

    public PttBinding Ptt { get; set; } = new();

    /// <summary>Off puts the recognized words in the call box instead, to check before sending.</summary>
    public bool AutoTransmit { get; set; } = true;

    /// <summary>A click in the headset when the microphone opens and closes.</summary>
    public bool SidetoneClick { get; set; } = true;

    /// <summary>Holding the button for less than this is taken for an accident.</summary>
    public int MinimumDurationMs { get; set; } = 250;

    /// <summary>A stuck button ends the call after this long.</summary>
    public int MaxDurationSeconds { get; set; } = 30;

    public int ThreadsToUse => VoiceOptions.ThreadsFor(Threads);

    public string ModelsFolder => !string.IsNullOrWhiteSpace(ModelsPath) ? ModelsPath
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenATC", "stt");
}

public enum SttProvider
{
    /// <summary>A model on this computer.</summary>
    Local,
    /// <summary>A web service, which gets to hear the speech.</summary>
    Api,
}

public enum PttKind { None, Joystick, Key }

/// <summary>The button the pilot holds to talk.</summary>
public sealed record PttBinding
{
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public PttKind Kind { get; init; }

    /// <summary>Which controller, so that it is found again after a restart or in another USB port.</summary>
    public string? DeviceId { get; init; }

    /// <summary>The controller's own name, for showing only.</summary>
    public string? DeviceName { get; init; }

    /// <summary>Counted from 1, as in the Windows controller settings.</summary>
    public int Button { get; init; }

    /// <summary>Keyboard key or mouse button, e.g. "RightCtrl" or "Mouse4". See <see cref="KeyNames"/>.</summary>
    public string? Key { get; init; }

    /// <summary>Null when nothing is bound.</summary>
    [JsonIgnore]
    public string? Label => Kind switch
    {
        PttKind.Joystick => $"{DeviceName ?? DeviceId} button {Button}",
        PttKind.Key => Key,
        _ => null,
    };
}
