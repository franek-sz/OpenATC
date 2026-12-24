using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenATC.Server.Radio;

/// <param name="PromptFile">The controller rules.</param>
/// <param name="ConfigFile">Set for programs that read the tools' address from a file.</param>
public sealed record CliSetup(string PromptFile, string McpUrl, string? ConfigFile = null)
{
    public Dictionary<string, string> Environment { get; init; } = [];
}

/// <param name="Session">To continue the conversation with.</param>
public sealed record CliAnswer(string? Session, string Text, string? Error);

/// <summary>What differs between the command line AIs.</summary>
public interface ICliProgram
{
    string Name { get; }
    string Command { get; }
    string ConfigKey { get; }
    bool UsesStdin => true;
    CliOptions Options { get; }

    /// <summary>Writes what the program needs into its working folder.</summary>
    CliSetup Prepare(string folder, string prompt, string mcpUrl);

    IEnumerable<string> Arguments(CliSetup setup, string? session, string message);
    CliAnswer Read(string output);
}

public static class CliPrograms
{
    /// <summary>Looks on PATH the way a shell would. Programs installed with npm are .cmd files on Windows.</summary>
    public static string? Find(string command)
    {
        string[] endings = OperatingSystem.IsWindows() ? [".exe", ".cmd", ".bat"] : [""];
        if (Path.HasExtension(command)) endings = ["", .. endings];
        var folders = Path.IsPathRooted(command) ? [""]
            : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return folders.SelectMany(_ => endings, (folder, ending) => Path.Combine(folder.Trim('"'), command + ending)).FirstOrDefault(File.Exists);
    }

    internal static string Write(string folder, string name, string text)
    {
        var path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path) || File.ReadAllText(path) != text) File.WriteAllText(path, text);
        return path;
    }

    /// <summary>One JSON object per line. Anything else the program prints is skipped.</summary>
    internal static IEnumerable<JsonObject> Lines(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            JsonObject? json = null;
            try
            {
                if (line.TrimStart().StartsWith('{')) json = JsonNode.Parse(line) as JsonObject;
            }
            catch (JsonException)
            {
                // A log line that happens to start with a brace.
            }
            if (json is not null) yield return json;
        }
    }

    internal static string? Text(this JsonNode? node, params string[] path)
    {
        foreach (var name in path) node = (node as JsonObject)?[name];
        return node?.ToString();
    }
}

public sealed class ClaudeCli(CliOptions options) : ICliProgram
{
    public string Name => "Claude Code";
    public string Command => "claude";
    public string ConfigKey => "Claude";
    public CliOptions Options => options;

    public CliSetup Prepare(string folder, string prompt, string mcpUrl) => new(
        CliPrograms.Write(folder, "prompt.md", prompt), mcpUrl,
        CliPrograms.Write(folder, "claude-mcp.json", new JsonObject
        {
            ["mcpServers"] = new JsonObject { ["openatc"] = new JsonObject { ["type"] = "http", ["url"] = mcpUrl } },
        }.ToJsonString()))
    {
        // The few tools there are should be in view from the start instead of having to be searched for.
        Environment = { ["ENABLE_TOOL_SEARCH"] = "false" },
    };

    public IEnumerable<string> Arguments(CliSetup setup, string? session, string message) =>
    [
        "-p", "--output-format", "json",
        "--system-prompt-file", setup.PromptFile,
        "--mcp-config", setup.ConfigFile!, "--strict-mcp-config",
        // The ATC tools and nothing else on this computer, whatever the pilot's own settings allow.
        "--tools", "", "--allowedTools", "mcp__openatc", "--setting-sources", "", "--disable-slash-commands", "--no-chrome",
        .. options.Model is { Length: > 0 } model ? new[] { "--model", model } : [],
        .. options.Effort is { Length: > 0 } effort ? new[] { "--effort", effort } : [],
        .. session is null ? [] : new[] { "--resume", session },
    ];

    public CliAnswer Read(string output)
    {
        var result = CliPrograms.Lines(output).LastOrDefault(l => l.Text("type") == "result");
        if (result is null) return new(null, "", "it gave no answer");
        var text = result.Text("result") ?? "";
        return new(result.Text("session_id"), text, result.Text("is_error") == "true" ? text.Length > 0 ? text : result.Text("subtype") : null);
    }
}

public sealed class CodexCli(CliOptions options) : ICliProgram
{
    public string Name => "Codex CLI";
    public string Command => "codex";
    public string ConfigKey => "Codex";
    public CliOptions Options => options;

    public CliSetup Prepare(string folder, string prompt, string mcpUrl) => new(CliPrograms.Write(folder, "prompt.md", prompt), mcpUrl);

    public IEnumerable<string> Arguments(CliSetup setup, string? session, string message) =>
    [
        "exec",
        .. session is null ? Array.Empty<string>() : ["resume"],
        "--json", "--skip-git-repo-check",
        // The sign-in still applies, but not the pilot's own tools and instructions.
        "--ignore-user-config", "--ignore-rules",
        "-c", $"model_instructions_file={setup.PromptFile.Replace('\\', '/')}",
        "-c", $"mcp_servers.openatc.url={setup.McpUrl}",
        // Nobody is there to confirm a state update.
        "-c", "mcp_servers.openatc.default_tools_approval_mode=approve",
        "-c", "sandbox_mode=read-only", "-c", "web_search=disabled",
        .. new[] { "shell_tool", "unified_exec", "apps", "plugins", "multi_agent", "image_generation", "view_image" }.SelectMany(f => new[] { "--disable", f }),
        .. options.Model is { Length: > 0 } model ? new[] { "-m", model } : [],
        .. options.Effort is { Length: > 0 } effort ? new[] { "-c", $"model_reasoning_effort={effort}" } : [],
        .. session is null ? Array.Empty<string>() : [session],
        "-",
    ];

    public CliAnswer Read(string output)
    {
        string? session = null, error = null;
        var text = "";
        var completed = false;
        foreach (var line in CliPrograms.Lines(output))
            switch (line.Text("type"))
            {
                case "thread.started": session = line.Text("thread_id"); break;
                case "item.completed" when line.Text("item", "type") == "agent_message": text = line.Text("item", "text") ?? ""; break;
                case "turn.completed": completed = true; break;
                case "turn.failed": error = line.Text("error", "message") ?? "no reason given"; break;
                // Also sent for problems it recovers from by itself.
                case "error": error ??= line.Text("message"); break;
            }
        return new(session, text, completed ? null : error ?? "it gave no answer");
    }
}

public sealed class AgyCli(CliOptions options) : ICliProgram
{
    public string Name => "Antigravity CLI";
    public string Command => "agy";
    public string ConfigKey => "Agy";
    public bool UsesStdin => false;
    public CliOptions Options => options;

    public CliSetup Prepare(string folder, string prompt, string mcpUrl)
    {
        var plugin = Path.Combine(".agents", "plugins", "openatc");
        CliPrograms.Write(folder, Path.Combine(plugin, "plugin.json"), """{"name":"openatc"}""");
        var config = CliPrograms.Write(folder, Path.Combine(plugin, "mcp_config.json"), new JsonObject
        {
            ["mcpServers"] = new JsonObject { ["openatc"] = new JsonObject { ["url"] = mcpUrl } },
        }.ToJsonString());
        var rules = CliPrograms.Write(folder, Path.Combine(plugin, "rules", "AGENTS.md"), prompt);
        return new(rules, mcpUrl, config);
    }

    public IEnumerable<string> Arguments(CliSetup setup, string? session, string message) =>
    [
        "--output-format", "json",
        "--disable-slash-commands",
        "--dangerously-skip-permissions",
        .. options.Model is { Length: > 0 } model ? new[] { "--model", model } : [],
        .. options.Effort is { Length: > 0 } effort ? new[] { "--effort", effort } : [],
        .. session is null ? Array.Empty<string>() : ["--resume", session],
        "-p", message,
    ];

    public CliAnswer Read(string output)
    {
        var result = CliPrograms.Lines(output).LastOrDefault(l => l.Text("status") is not null);
        if (result is null) return new(null, "", "it gave no answer");
        var text = result.Text("response") ?? "";
        var ok = string.Equals(result.Text("status"), "SUCCESS", StringComparison.OrdinalIgnoreCase);
        var error = ok ? null : result.Text("error") is { Length: > 0 } message ? message : result.Text("status");
        return new(result.Text("conversation_id") is { Length: > 0 } id ? id : null, text, error);
    }
}
