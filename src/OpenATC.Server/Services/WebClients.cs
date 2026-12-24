using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace OpenATC.Server.Services;

public sealed class SimBriefClient(HttpClient http)
{
    public async Task<(FlightPlan? Plan, string? Error)> FetchAsync(string username, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(
                $"https://www.simbrief.com/api/xml.fetcher.php?username={Uri.EscapeDataString(username)}&json=1", cancellationToken);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var status = json.RootElement.TryGetProperty("fetch", out var fetch) && fetch.TryGetProperty("status", out var s) ? s.ToString() : "";
            if (status.StartsWith("Error", StringComparison.OrdinalIgnoreCase)) return (null, $"SimBrief: {status}");
            return FlightPlan.FromSimBrief(json.RootElement) is { } plan ? (plan, null) : (null, "SimBrief returned no usable flight plan.");
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException)
        {
            return (null, $"SimBrief could not be reached: {e.Message}");
        }
    }
}

public sealed record Metar(string Raw, double? QnhHpa);

public sealed class WeatherClient(HttpClient http, TimeProvider time)
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);
    private readonly Dictionary<string, (DateTimeOffset At, Metar Metar)> _cache = [];

    /// <summary>A recent report that has already been fetched, without waiting for the network.</summary>
    public Metar? Cached(string? icao)
    {
        lock (_cache)
            return icao is not null && _cache.TryGetValue(icao, out var hit) && time.GetUtcNow() - hit.At < CacheFor ? hit.Metar : null;
    }

    public async Task<Metar?> GetMetarAsync(string icao, CancellationToken cancellationToken)
    {
        if (Cached(icao) is { } known) return known;
        try
        {
            var text = await http.GetStringAsync($"https://aviationweather.gov/api/data/metar?ids={Uri.EscapeDataString(icao)}&format=json", cancellationToken);
            if (Parse(text) is not { } metar) return null;
            lock (_cache) _cache[icao] = (time.GetUtcNow(), metar);
            return metar;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException)
        {
            return null;
        }
    }

    public static Metar? Parse(string text)
    {
        // An airport without a station gives an empty body rather than an empty list.
        if (string.IsNullOrWhiteSpace(text)) return null;
        using var json = JsonDocument.Parse(text);
        if (json.RootElement.ValueKind != JsonValueKind.Array || json.RootElement.GetArrayLength() == 0) return null;
        var report = json.RootElement[0];
        if (!report.TryGetProperty("rawOb", out var raw) || raw.GetString() is not { } rawText) return null;
        return new(rawText, report.TryGetProperty("altim", out var q) && q.ValueKind == JsonValueKind.Number ? q.GetDouble() : null);
    }
}

/// <summary>The pilot's chat: receives ATC-initiated events for the model to turn into radio calls, and reports its replies.</summary>
public sealed class OpenCodeClient(HttpClient http, OpenAtcOptions options, ILogger<OpenCodeClient> logger)
{
    public bool Enabled => !string.IsNullOrWhiteSpace(options.OpenCodeUrl) && !string.IsNullOrWhiteSpace(options.OpenCodeDirectory);

    public async Task<bool> SendEventAsync(string text, string label, CancellationToken cancellationToken)
    {
        try
        {
            if (await FindSessionAsync(cancellationToken) is not { } session)
            {
                logger.LogWarning("No ATC chat session is open in {Directory}", options.OpenCodeDirectory);
                return false;
            }
            using var request = Request(HttpMethod.Post, $"/api/session/{session}/synthetic");
            request.Content = JsonContent.Create(new { text, description = label });
            using var response = await http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Could not reach OpenCode: {Message}", e.Message);
            return false;
        }
    }

    /// <param name="model">"provider/model" or "provider/model#variant". Null for the one set in OpenCode.</param>
    public async Task<string> CreateSessionAsync(string title, string? model, CancellationToken cancellationToken)
    {
        object? chosen = null;
        if (!string.IsNullOrWhiteSpace(model))
        {
            var parts = model.Split('/', 2);
            if (parts.Length < 2) throw new JsonException($"The model \"{model}\" must be written as provider/model.");
            var name = parts[1].Split('#', 2);
            chosen = name.Length > 1 ? new { providerID = parts[0], id = name[0], variant = name[1] } : new { providerID = parts[0], id = name[0] };
        }
        using var json = await PostAsync("/api/session",
            chosen is null ? new { title, agent = "atc", location = new { directory = options.OpenCodeDirectory } }
                : new { title, agent = "atc", location = new { directory = options.OpenCodeDirectory }, model = chosen }, cancellationToken);
        return json!.RootElement.GetProperty("data").GetProperty("id").GetString()!;
    }

    /// <summary>Asks a question. The answer arrives among the <see cref="EventsAsync">events</see>.</summary>
    public async Task PromptAsync(string session, string text, CancellationToken cancellationToken) =>
        (await PostAsync($"/api/session/{session}/prompt", new { text }, cancellationToken))?.Dispose();

    public async Task InterruptAsync(string session, CancellationToken cancellationToken)
    {
        try
        {
            (await PostAsync($"/api/session/{session}/interrupt", null, cancellationToken))?.Dispose();
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException)
        {
            logger.LogWarning("Could not stop OpenCode: {Message}", e.Message);
        }
    }

    private async Task<JsonDocument?> PostAsync(string path, object? body, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"{(int)response.StatusCode} {(text.Length > 300 ? text[..300] : text)}");
        return text.Length == 0 ? null : JsonDocument.Parse(text);
    }

    /// <summary>Everything that happens in OpenCode, as JSON, until the connection ends.</summary>
    public async IAsyncEnumerable<string> EventsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, "/api/event");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken));
        // OpenCode sends a heartbeat, so a long silence means the connection is dead.
        while (await reader.ReadLineAsync(cancellationToken).AsTask().WaitAsync(TimeSpan.FromMinutes(1), cancellationToken) is { } line)
            if (line.StartsWith("data:", StringComparison.Ordinal)) yield return line[5..];
    }

    /// <summary>The chat the pilot used last, so starting a new one in OpenCode just works.</summary>
    private async Task<string?> FindSessionAsync(CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, $"/api/session?limit=20&order=desc&directory={Uri.EscapeDataString(options.OpenCodeDirectory!)}");
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return json.RootElement.GetProperty("data").EnumerateArray()
            .Where(s => s.TryGetProperty("agent", out var agent) && agent.GetString() == "atc")
            .OrderByDescending(s => s.GetProperty("time").GetProperty("updated").GetDouble())
            .Select(s => s.GetProperty("id").GetString())
            .FirstOrDefault();
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, options.OpenCodeUrl!.TrimEnd('/') + path);
        if (Environment.GetEnvironmentVariable("OPENCODE_PASSWORD") is { Length: > 0 } password)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"opencode:{password}")));
        return request;
    }
}
