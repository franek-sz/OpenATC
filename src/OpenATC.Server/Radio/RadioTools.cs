using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace OpenATC.Server.Radio;

/// <summary>
/// The ATC tools as the Radio Web UI's own brain sees them, on /radio/mcp. The context comes with every message,
/// the reply is spoken by the radio, and only the pilot's button starts a new flight, so none of that is offered.
/// </summary>
public static class RadioTools
{
    public const string Path = "/radio/mcp";
    public const string SayParameter = "say";
    public static readonly string[] Hidden = ["get_atc_context", "speak_transmission", "start_new_flight"];

    /// <summary>Applies to connections made to <see cref="Path"/> only; other chat clients on /mcp are not affected.</summary>
    public static Task Configure(HttpContext http, McpServerOptions options, CancellationToken cancellationToken)
    {
        if (!http.Request.Path.StartsWithSegments(Path)) return Task.CompletedTask;
        var offered = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var tool in options.ToolCollection ?? [])
            if (!Hidden.Contains(tool.ProtocolTool.Name)) offered.Add(new WithoutSay(tool));
        options.ToolCollection = offered;
        options.ServerInstructions = null;
        return Task.CompletedTask;
    }

    /// <summary>A copy, because the original is shared with every other connection.</summary>
    private sealed class WithoutSay(McpServerTool tool) : DelegatingMcpServerTool(tool)
    {
        public override Tool ProtocolTool { get; } = Copy(tool.ProtocolTool);

        private static Tool Copy(Tool original)
        {
            var schema = JsonObject.Create(original.InputSchema)!;
            (schema["properties"] as JsonObject)?.Remove(SayParameter);
            return new()
            {
                Name = original.Name,
                Title = original.Title,
                Description = original.Description,
                Annotations = original.Annotations,
                InputSchema = JsonSerializer.SerializeToElement(schema),
            };
        }
    }
}
