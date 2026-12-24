using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Server;
using OpenATC.Server.Services;
using OpenATC.Server.Tools;

namespace OpenATC.Server.Radio;

/// <summary>
/// Talks to any chat completions API and runs the ATC tools inside this process, so a reply costs
/// one or two requests and nothing else.
/// </summary>
public sealed class OpenAiCompatibleBrain : IAtcBrain
{
    private const int MaxRounds = 6;
    private const int RadioLogLimit = 60;
    private const int RadioLogKept = 40;

    private readonly HttpClient _http;
    private readonly ApiOptions _options;
    private readonly AtcPrompts _prompts;
    private readonly ILogger _logger;
    private readonly Dictionary<string, AIFunction> _tools;
    private readonly JsonArray _toolSchemas;

    /// <summary>
    /// Kept as plain text instead of as messages: some providers refuse a conversation whose earlier answers
    /// come back without their reasoning, and old tool results would only mislead.
    /// </summary>
    private readonly List<string> _radioLog = [];

    public OpenAiCompatibleBrain(IHttpClientFactory http, OpenAtcOptions options, AtcPrompts prompts, IServiceProvider services, ILogger<OpenAiCompatibleBrain> logger)
    {
        _http = http.CreateClient(nameof(OpenAiCompatibleBrain));
        (_options, _prompts, _logger) = (options.Brain.Api, prompts, logger);
        _tools = new[] { typeof(AtcTools), typeof(LookupTools) }.SelectMany(type => Functions(ActivatorUtilities.CreateInstance(services, type)))
            .ToDictionary(f => f.Name);
        _toolSchemas = new([.. _tools.Values.Select(f => new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = f.Name, ["description"] = f.Description, ["parameters"] = JsonObject.Create(f.JsonSchema),
            },
        })]);
    }

    public string Name => string.IsNullOrWhiteSpace(_options.Model) ? "Direct API" : _options.Model;

    public string? Problem =>
        string.IsNullOrWhiteSpace(_options.Model) ? "No model is set. Set Brain:Api:Model in config/openatc.json."
        : !Uri.TryCreate(_options.BaseUrl, UriKind.Absolute, out _) ? "Brain:Api:BaseUrl in config/openatc.json is not a web address."
        : _options.Key is null && !_options.IsLocal ? "No API key is set. Set Brain:Api:ApiKey or ApiKeyVariable in config/openatc.json."
        : null;

    public void Reset() => _radioLog.Clear();

    public async Task<string> ReplyAsync(BrainTurn turn, CancellationToken cancellationToken)
    {
        var messages = new JsonArray(Message("system", SystemPrompt(turn.Context)), Message("user", turn.Message));
        var earlier = "";
        for (var round = 1; ; round++)
        {
            var answer = await CompleteAsync(messages, mayUseTools: round < MaxRounds, cancellationToken);
            var text = answer["content"] is JsonValue content && content.TryGetValue<string>(out var written) ? RadioReply.Clean(written) : null;
            if (answer["tool_calls"] is not JsonArray { Count: > 0 } calls || round == MaxRounds)
            {
                // Some models write the transmission next to their last tool call and then have nothing to add.
                var reply = text ?? earlier;
                Remember(turn.Text, reply);
                return reply;
            }
            earlier = text ?? earlier;
            // Sent back exactly as it came: it can hold reasoning or signatures the provider wants to see again.
            messages.Add(answer.DeepClone());
            foreach (var call in calls.OfType<JsonObject>())
                messages.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = call["id"]?.DeepClone(),
                    ["content"] = await CallAsync(call["function"] as JsonObject, cancellationToken),
                });
        }
    }

    /// <summary>The rules come first and the log only grows, so providers can reuse what they have already read.</summary>
    private string SystemPrompt(string context)
    {
        using var json = JsonDocument.Parse(context);
        PhraseologyStyle? style = json.RootElement.TryGetProperty("phraseology", out var region)
            && (region.ValueKind == JsonValueKind.String ? region : region.GetProperty("style")).GetString() is { } name
            && Enum.TryParse<PhraseologyStyle>(name, out var known) ? known : null;
        var prompt = _prompts.Build(style);
        return _radioLog.Count == 0 ? prompt : $"{prompt}\n\n# Radio so far\n\n{string.Join("\n", _radioLog)}";
    }

    private void Remember(string said, string reply)
    {
        _radioLog.Add(said.StartsWith("[ATC_EVENT]", StringComparison.Ordinal) ? said.Split('\n')[0] : $"Pilot: {said}");
        if (reply.Length > 0) _radioLog.Add($"ATC: {reply}");
        if (_radioLog.Count > RadioLogLimit) _radioLog.RemoveRange(0, _radioLog.Count - RadioLogKept);
    }

    private static JsonObject Message(string role, string content) => new() { ["role"] = role, ["content"] = content };

    private async Task<JsonObject> CompleteAsync(JsonArray messages, bool mayUseTools, CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["model"] = _options.Model, ["messages"] = messages.DeepClone(), ["tools"] = _toolSchemas.DeepClone() };
        if (!mayUseTools) body["tool_choice"] = "none";
        if (!string.IsNullOrWhiteSpace(_options.ReasoningEffort)) body["reasoning_effort"] = _options.ReasoningEffort;
        foreach (var (name, value) in _options.ExtraBody ?? []) body[name] = value?.DeepClone();

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, _options.BaseUrl.TrimEnd('/') + "/chat/completions")
                {
                    Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
                };
                if (_options.Key is { } key) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using var response = await _http.SendAsync(request, cancellationToken);
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                if (response.IsSuccessStatusCode)
                    return JsonNode.Parse(text)?["choices"]?[0]?["message"] as JsonObject
                        ?? throw new BrainException($"{Name} sent an answer without a message.");
                if (attempt > 1 || !IsTemporary(response.StatusCode))
                    throw new BrainException($"{Name} refused the request ({(int)response.StatusCode}): {ErrorText(text)}");
            }
            catch (HttpRequestException e) when (attempt > 1)
            {
                throw new BrainException($"{Name} could not be reached: {e.Message}", e);
            }
            catch (HttpRequestException e)
            {
                _logger.LogWarning("{Name} could not be reached, trying again: {Message}", Name, e.Message);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentOutOfRangeException)
            {
                throw new BrainException($"{Name} sent an answer that could not be read.", e);
            }
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    private static bool IsTemporary(HttpStatusCode status) => status == HttpStatusCode.TooManyRequests || (int)status >= 500;

    private static string ErrorText(string body)
    {
        try
        {
            var error = JsonNode.Parse(body) is JsonObject json ? json["error"] : null;
            var message = (error is JsonObject details ? details["message"] : error)?.ToString();
            if (!string.IsNullOrWhiteSpace(message)) return Shorten(message);
        }
        catch (JsonException)
        {
            // Not every proxy answers in JSON.
        }
        return Shorten(body);

        static string Shorten(string text) => text.Length > 300 ? text[..300] + "..." : text;
    }

    private async Task<string> CallAsync(JsonObject? function, CancellationToken cancellationToken)
    {
        var name = function?["name"]?.ToString() ?? "";
        if (!_tools.TryGetValue(name, out var tool)) return ToolJson.Error($"There is no tool {name}.");
        try
        {
            // Text according to the standard, but some servers send the object itself.
            var given = function!["arguments"] is JsonValue text && text.TryGetValue<string>(out var json)
                ? JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) : function["arguments"];
            var arguments = (given as JsonObject ?? []).Where(a => a.Value is not null)
                .ToDictionary(a => a.Key, a => (object?)JsonSerializer.SerializeToElement(a.Value));
            _logger.LogInformation("Tool {Name} {Arguments}", name, given?.ToJsonString());
            return (await tool.InvokeAsync(new(arguments), cancellationToken))?.ToString() ?? "";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogWarning("Tool {Name} failed: {Message}", name, e.Message);
            return ToolJson.Error($"The call failed: {e.Message}");
        }
    }

    private static IEnumerable<AIFunction> Functions(object tools) =>
        from method in tools.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
        let tool = method.GetCustomAttribute<McpServerToolAttribute>()
        where tool?.Name is not null && !RadioTools.Hidden.Contains(tool.Name)
        select AIFunctionFactory.Create(method, tools, new AIFunctionFactoryOptions
        {
            Name = tool.Name,
            Description = method.GetCustomAttribute<DescriptionAttribute>()?.Description,
            ConfigureParameterBinding = p => p.Name == RadioTools.SayParameter
                ? new() { ExcludeFromSchema = true, BindParameter = (_, _) => null } : default,
        });
}
