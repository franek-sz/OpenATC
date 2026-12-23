using System.ComponentModel;
using ModelContextProtocol.Server;
using OpenATC.Server.Voice;

namespace OpenATC.Server.Tools;

/// <summary>For chat clients other than OpenCode, whose replies cannot be listened to. Not offered to OpenCode.</summary>
[McpServerToolType]
public sealed class VoiceTools(RadioVoice voice)
{
    public const string Instructions = "Pass every radio transmission to speak_transmission, word for word as you write it in your reply, so the pilot hears it.";

    [McpServerTool(Name = "speak_transmission")]
    [Description("Plays your radio transmission in the pilot's headset. Call it once per reply, after all other tools, with exactly the text you are about to write. Returns immediately.")]
    public string SpeakTransmission([Description("The transmission, word for word. Numbers and codes as written; pronunciation is handled.")] string text) =>
        ToolJson.Serialize(new { Played = voice.Transmit(text, voice.CurrentSpeaker()) });
}
