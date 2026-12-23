using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using OpenATC.Server.Voice;

namespace OpenATC.Server.Tools;

/// <summary>For chat clients other than OpenCode, whose replies cannot be listened to. Not offered to OpenCode.</summary>
[McpServerToolType]
public sealed class VoiceTools(HandedOverReplies replies)
{
    public const string Instructions = "The pilot hears a radio transmission only if you pass it on, word for word as you write it in your reply. "
        + "When you call update_atc_state, put the transmission in its 'say' parameter: that records and speaks it in one step. "
        + "Use speak_transmission only for a reply that changes no state. Never use both for the same reply.";

    [McpServerTool(Name = "speak_transmission")]
    [Description("Plays your radio transmission in the pilot's headset. Only for replies without an update_atc_state call; otherwise use that tool's 'say'. Give exactly the text you are about to write. Returns immediately.")]
    public string SpeakTransmission([Description("The transmission, word for word. Numbers and codes as written; pronunciation is handled.")] string text) =>
        ToolJson.Serialize(new { Played = replies.Speak(text) });

    /// <summary>Takes 'say' off the tools where nothing would speak it, so a model does not put its reply there instead of in the chat.</summary>
    public static void HideSay(McpServerOptions options)
    {
        foreach (var tool in options.ToolCollection ?? [])
        {
            var schema = JsonObject.Create(tool.ProtocolTool.InputSchema)!;
            if (schema["properties"] is JsonObject properties && properties.Remove("say"))
                tool.ProtocolTool.InputSchema = JsonSerializer.SerializeToElement(schema);
        }
    }
}
