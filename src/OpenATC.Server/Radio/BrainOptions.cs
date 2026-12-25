using System.Globalization;
using System.Text.Json.Nodes;

namespace OpenATC.Server.Radio;

public enum BrainKind
{
    /// <summary>The first one that is set up: Api, Claude, Codex, OpenCode, Agy.</summary>
    Auto,
    Api, OpenCode, Claude, Codex, Agy,
}

/// <summary>Which AI answers in the Radio Web UI. Bound from "OpenAtc:Brain" in config/openatc.json.</summary>
public sealed class BrainOptions
{
    public BrainKind Type { get; set; }

    /// <summary>How long one reply may take before ATC gives up on it.</summary>
    public int TimeoutSeconds { get; set; } = 60;

    public ApiOptions Api { get; set; } = new();
    public ModelOptions OpenCode { get; set; } = new();
    public CliOptions Claude { get; set; } = new() { Model = "sonnet", Effort = "low" };
    public CliOptions Codex { get; set; } = new() { Effort = "low" };
    public CliOptions Agy { get; set; } = new() { Model = "gemini-4-hydrogen-low", Effort = "low" };
}

public class ModelOptions
{
    /// <summary>Empty means the program's own default.</summary>
    public string? Model { get; set; }
}

public sealed class CliOptions : ModelOptions
{
    /// <summary>Full path of the program, if it is not on PATH.</summary>
    public string? Command { get; set; }

    /// <summary>Reasoning effort, in the program's own words. Empty means its default.</summary>
    public string? Effort { get; set; }
}

/// <summary>A web service with an OpenAI-compatible API.</summary>
public class EndpointOptions : ModelOptions
{
    /// <summary>Everything before "/chat/completions" or "/audio/transcriptions".</summary>
    public string BaseUrl { get; set; } = "";

    public string? ApiKey { get; set; }

    /// <summary>Name of an environment variable that holds the key, to keep it out of the config file.</summary>
    public string? ApiKeyVariable { get; set; }

    public string? Key => !string.IsNullOrWhiteSpace(ApiKey) ? ApiKey.Trim()
        : string.IsNullOrWhiteSpace(ApiKeyVariable) ? null
        : Environment.GetEnvironmentVariable(ApiKeyVariable) is { Length: > 0 } key ? key.Trim() : null;

    public bool IsLocal => Uri.TryCreate(BaseUrl, UriKind.Absolute, out var url) && url.IsLoopback;
}

public sealed class ApiOptions : EndpointOptions
{
    public ApiOptions() => BaseUrl = "https://api.deepseek.com";

    public string? ReasoningEffort { get; set; }

    /// <summary>Anything else the provider wants in the request, e.g. {"thinking": {"type": "disabled"}}.</summary>
    internal JsonObject? ExtraBody { get; set; }

    /// <summary>Configuration only knows text, so numbers and booleans are recognised by their looks.</summary>
    internal static JsonNode? ToJson(IConfigurationSection section)
    {
        var children = section.GetChildren().ToList();
        if (children.Count == 0)
            return section.Value is not { } text ? null
                : bool.TryParse(text, out var yes) ? JsonValue.Create(yes)
                : long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) ? JsonValue.Create(whole)
                : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? JsonValue.Create(number)
                : JsonValue.Create(text);
        if (children.All(c => int.TryParse(c.Key, out _))) return new JsonArray([.. children.Select(ToJson)]);
        return new JsonObject(children.Select(c => KeyValuePair.Create(c.Key, ToJson(c))));
    }
}
