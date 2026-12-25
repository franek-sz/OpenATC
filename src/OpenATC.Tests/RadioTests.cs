using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using OpenATC.Server;
using OpenATC.Server.Radio;
using OpenATC.Server.Services;
using OpenATC.Server.Voice;

namespace OpenATC.Tests;

/// <summary>Answers as the test says, after doing to the ATC state what a model would do through the tools.</summary>
internal sealed class FakeBrain(AtcStateMachine atc) : IAtcBrain
{
    public Channel<BrainTurn> Asked { get; } = Channel.CreateUnbounded<BrainTurn>();
    public Func<BrainTurn, CancellationToken, Task<string>> Answer { get; set; } = (_, _) => Task.FromResult("Roger");
    public int Resets { get; private set; }
    public string Name => "Fake";
    public string? Problem { get; set; }
    public void Reset() => Resets++;

    public Task<string> ReplyAsync(BrainTurn turn, CancellationToken cancellationToken)
    {
        Asked.Writer.TryWrite(turn);
        return Answer(turn, cancellationToken);
    }

    public void Update(AtcUpdate update) => Assert.Empty(atc.Apply(update).Errors);
}

/// <summary>Drives the Radio Web UI's endpoints the way its page does.</summary>
public sealed class RadioServerTests : IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private readonly FakeTts _tts = new();
    private readonly WebApplicationFactory<Program> _server;
    private readonly HttpClient _http;
    private readonly FakeBrain _brain;
    private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(60));
    private IAsyncEnumerator<(string Event, JsonElement Data)> _stream = null!;

    public RadioServerTests()
    {
        _server = Server();
        _http = _server.CreateClient();
        _brain = (FakeBrain)_server.Services.GetRequiredService<IAtcBrain>();
    }

    private WebApplicationFactory<Program> Server(params (string Name, string Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("OpenAtc:Mode", "Mock").UseSetting("OpenAtc:Web", "true");
            foreach (var (name, value) in settings) b.UseSetting(name, value);
            new FakeSpeech().Install(b);
            b.ConfigureTestServices(s => s.RemoveAll<ITtsProvider>().AddSingleton<ITtsProvider>(_tts)
                .AddSingleton<IAudioOutput>(new FakeAudio()).AddSingleton<IAtcBrain, FakeBrain>()
                .ConfigureHttpClientDefaults(c => c.ConfigurePrimaryHttpMessageHandler(() => new SimBrief())));
        });

    /// <summary>Knows one pilot.</summary>
    private sealed class SimBrief : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(request.RequestUri!.Query.Contains("username=pilot&")
                    ? """{"fetch":{"status":"Success"},"origin":{"icao_code":"EPWA"},"destination":{"icao_code":"EDDF"},"atc":{"callsign":"LOT123"}}"""
                    : """{"fetch":{"status":"Error: Unknown UserID"}}"""),
            });
    }

    public async Task InitializeAsync()
    {
        _stream = StreamAsync().GetAsyncEnumerator();
        Assert.Equal("transcript", (await NextAsync(e => e != "state")).Event);
    }

    public async Task DisposeAsync()
    {
        await _stop.CancelAsync();
        await _server.DisposeAsync();
    }

    private async IAsyncEnumerable<(string, JsonElement)> StreamAsync()
    {
        using var reader = new StreamReader(await _http.GetStreamAsync("/radio/stream", _stop.Token));
        var name = "";
        while (await reader.ReadLineAsync(_stop.Token) is { } line)
            if (line.StartsWith("event: ")) name = line[7..];
            else if (line.StartsWith("data: ")) yield return (name, JsonDocument.Parse(line[6..]).RootElement);
    }

    private async Task<(string Event, JsonElement Data)> NextAsync(Func<string, bool> wanted)
    {
        while (await _stream.MoveNextAsync().AsTask().WaitAsync(Patience))
            if (wanted(_stream.Current.Event)) return _stream.Current;
        throw new InvalidOperationException("The stream ended.");
    }

    private async Task<(string? Kind, string? Text, string? Frequency, string? Station)> NextEntryAsync()
    {
        var (_, entry) = await NextAsync(e => e == "entry");
        return (Read("kind"), Read("text"), Read("frequency"), Read("station"));
        string? Read(string name) => entry.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    private async Task TransmitAsync(string text) =>
        Assert.Equal(HttpStatusCode.Accepted, (await _http.PostAsJsonAsync("/radio/transmit", new { text })).StatusCode);

    private async Task PatchAsync(object patch) => (await _http.PostAsJsonAsync("/mock/aircraft", patch)).EnsureSuccessStatusCode();

    private Task<JsonElement> StateAsync() => _http.GetFromJsonAsync<JsonElement>("/radio/state");

    [Fact]
    public async Task ACallIsAnsweredSpokenAndGatedByTheCockpitRadio()
    {
        _brain.Answer = (_, _) =>
        {
            _brain.Update(new() { Controller = "Warsaw Delivery", Callsign = "LOT 123", Origin = "EPWA", HandoffController = "Warsaw Ground", HandoffFrequencyMhz = 121.905 });
            return Task.FromResult("**LOT 123, contact Warsaw Ground 121.905**");
        };
        await TransmitAsync("Warsaw Delivery, LOT 123, radio check");
        Assert.Equal(("Pilot", "Warsaw Delivery, LOT 123, radio check"), ((await NextEntryAsync()) is var p ? (p.Kind, p.Text) : default));
        // On first contact the reply itself names the controller, who is not the one the pilot is sent to.
        Assert.Equal(("Atc", "LOT 123, contact Warsaw Ground 121.905", "121.605", "Warsaw Delivery"), await NextEntryAsync());
        Assert.True(_tts.Spoken.TryTake(out var spoken, Patience));
        Assert.Equal(VoiceCatalog.Load().For(ControllerRole.Delivery, "EPWA", true).First(), spoken.Voice);

        var turn = await _brain.Asked.Reader.ReadAsync();
        Assert.Equal("CLR", JsonDocument.Parse(turn.Context).RootElement.GetProperty("first_contact").GetProperty("tuned_station_type").GetString());
        Assert.StartsWith("Warsaw Delivery, LOT 123, radio check\n\n[ATC_CONTEXT]\n{", turn.Message);

        // Nobody listens here, so the model is not even asked.
        await PatchAsync(new { com1 = 122.8 });
        await TransmitAsync("Ground, LOT 123");
        await NextEntryAsync();
        Assert.Equal(("Static", "[static - no response on 122.800]", "122.800", null), await NextEntryAsync());
        Assert.False(_brain.Asked.Reader.TryRead(out _));

        var state = await StateAsync();
        Assert.Equal(("NO_RESPONSE", "Warsaw Ground", "121.905"), (state.GetProperty("gate").GetString(),
            state.GetProperty("controller").GetString(), state.GetProperty("expectedFrequency").GetString()));
        Assert.Equal("NO_RESPONSE", state.GetProperty("radios")[0].GetProperty("status").GetString());
        await PatchAsync(new { com2 = 121.905 });
        var radios = (await StateAsync()).GetProperty("radios");
        // Tuned right, but on the radio that is not selected.
        Assert.Equal(("OK", false), (radios[1].GetProperty("status").GetString(), radios[1].GetProperty("transmit").GetBoolean()));
    }

    [Fact]
    public async Task AtcSpeaksFirstWithoutShowingWhy()
    {
        _brain.Answer = (turn, _) =>
        {
            if (!turn.Text.StartsWith("[ATC_EVENT]"))
            {
                _brain.Update(new() { Controller = "Warsaw Tower", Origin = "EPWA", Phase = FlightPhase.TAKEOFF, Runway = "11" });
                return Task.FromResult("LOT 123, runway 11, cleared for take-off");
            }
            _brain.Update(new() { HandoffController = "Warsaw Departure", HandoffFrequencyMhz = 125.055, Phase = FlightPhase.DEPARTURE });
            return Task.FromResult("LOT 123, contact Departure 125.055\n[ATC_EVENT] Airborne");
        };
        await PatchAsync(new { com1 = 118.305 });
        await TransmitAsync("Warsaw Tower, LOT 123, ready for departure");
        await NextEntryAsync();
        await NextEntryAsync();
        await PatchAsync(new { onGround = false, altitudeFt = 2600, altitudeAglFt = 2200, verticalSpeedFpm = 1800, groundSpeedKt = 170 });

        // The very next line is the controller's: no trace of the event in between, nor of the marker the model repeated.
        Assert.Equal(("Atc", "LOT 123, contact Departure 125.055", "118.305", "Warsaw Tower"), await NextEntryAsync());
        Assert.Contains("[ATC_EVENT] Airborne", (await ReadLastTurnAsync()).Text);
        await using var second = StreamAsync().GetAsyncEnumerator();
        await second.MoveNextAsync();
        Assert.Equal("transcript", second.Current.Item1);
        Assert.Equal(3, second.Current.Item2.GetArrayLength());
        Assert.DoesNotContain("ATC_", second.Current.Item2.GetRawText());

        async Task<BrainTurn> ReadLastTurnAsync()
        {
            await _brain.Asked.Reader.ReadAsync();
            return await _brain.Asked.Reader.ReadAsync();
        }
    }

    [Fact]
    public async Task AFailedOrStaleEventStaysInvisible()
    {
        var radio = _server.Services.GetRequiredService<RadioSession>();
        var atc = _server.Services.GetRequiredService<AtcStateMachine>();
        _brain.Update(new() { Controller = "Warsaw Delivery" });
        var release = new TaskCompletionSource<string>();
        _brain.Answer = (turn, _) => turn.Text switch
        {
            "first" => release.Task,
            "second" => Task.FromResult("Second answer"),
            _ => throw new BrainException("broken"),
        };
        radio.Raise(new("a", "Fails", "f", "a"), atc.Snapshot());
        await _brain.Asked.Reader.ReadAsync();
        await TransmitAsync("first");
        await _brain.Asked.Reader.ReadAsync();
        // Raised while the first call was being answered, whose answer then changes the situation.
        radio.Raise(new("b", "Stale", "f", "a"), atc.Snapshot());
        await TransmitAsync("second");
        _brain.Update(new() { Squawk = "1234" });
        release.SetResult("First answer");

        Assert.Equal("second", (await _brain.Asked.Reader.ReadAsync().AsTask().WaitAsync(Patience)).Text);
        List<string?> lines = [];
        while (lines.LastOrDefault() != "Second answer") lines.Add((await NextEntryAsync()).Text);
        Assert.Equal(["first", "second", "First answer", "Second answer"], lines);
    }

    [Fact]
    public async Task ANewFlightCutsOffTheAnswerAndForgetsEverything()
    {
        _brain.Answer = async (_, cancellationToken) =>
        {
            _brain.Update(new() { Controller = "Warsaw Delivery" });
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return "never";
        };
        await TransmitAsync("Hello");
        await _brain.Asked.Reader.ReadAsync();
        Assert.Equal("Warsaw Delivery", (await StateAsync()).GetProperty("controller").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await _http.PostAsync("/radio/reset", null).WaitAsync(Patience)).StatusCode);
        Assert.Equal(1, _brain.Resets);
        Assert.False((await StateAsync()).TryGetProperty("controller", out _));
        var (_, transcript) = await NextAsync(e => e == "transcript");
        Assert.Equal(0, transcript.GetArrayLength());

        _brain.Answer = (_, _) => Task.FromResult("New flight");
        await TransmitAsync("Hello again");
        await NextEntryAsync();
        Assert.Equal("New flight", (await NextEntryAsync()).Text);
    }

    [Fact]
    public async Task ProblemsAreToldInPlainWords()
    {
        _brain.Answer = (_, _) => throw new BrainException("The key is wrong.");
        await TransmitAsync("Hello");
        await NextEntryAsync();
        Assert.Equal(("Notice", "No answer from ATC. The key is wrong."), (await NextEntryAsync()) is var a ? (a.Kind, a.Text) : default);

        _brain.Problem = "No model is set.";
        await TransmitAsync("Hello");
        await NextEntryAsync();
        Assert.Equal("No model is set.", (await NextEntryAsync()).Text);

        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/radio/transmit", new { text = " " })).StatusCode);
        var simBrief = await _http.PostAsJsonAsync("/radio/simbrief", new { });
        Assert.True((await simBrief.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("needsUsername").GetBoolean());
    }

    [Fact]
    public async Task LoadsTheFlightPlanWithoutAskingTheModel()
    {
        var unknown = await _http.PostAsJsonAsync("/radio/simbrief", new { username = "nobody" });
        Assert.Contains("Unknown UserID", await unknown.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await _http.PostAsJsonAsync("/radio/simbrief", new { username = " pilot " })).StatusCode);
        Assert.Equal("Flight plan loaded: LOT123 EPWA to EDDF", (await NextEntryAsync()).Text);
        Assert.Equal("EDDF", (await StateAsync()).GetProperty("plan").GetProperty("destination").GetString());
        Assert.False(_brain.Asked.Reader.TryRead(out _));
    }

    [Fact]
    public async Task VoiceCanBeMutedAndTested()
    {
        async Task<HttpStatusCode> Post(string path, object body) => (await _http.PostAsJsonAsync(path, body)).StatusCode;
        Assert.Equal(HttpStatusCode.NoContent, await Post("/radio/voice/test", new { }));
        Assert.True(_tts.Spoken.TryTake(out _, Patience));
        Assert.Equal(HttpStatusCode.NoContent, await Post("/radio/voice", new { muted = true, volume = 7 }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post("/radio/voice/test", new { }));
        var voice = (await StateAsync()).GetProperty("voice");
        Assert.Equal((true, 1), (voice.GetProperty("muted").GetBoolean(), voice.GetProperty("volume").GetDouble()));
        await TransmitAsync("Hello");
        await NextEntryAsync();
        await NextEntryAsync();
        Assert.Empty(_tts.Spoken);
    }

    [Fact]
    public async Task ServesThePageAndRefusesOtherSites()
    {
        var page = await _http.GetAsync("/");
        Assert.Equal("text/html", page.Content.Headers.ContentType!.MediaType);
        Assert.Contains("default-src 'self'", page.Headers.GetValues("Content-Security-Policy").Single());
        foreach (var file in new[] { "radio.js", "radio.css", "icon.svg" })
        {
            Assert.Contains(file, await page.Content.ReadAsStringAsync());
            (await _http.GetAsync("/" + file)).EnsureSuccessStatusCode();
        }

        async Task<HttpStatusCode> ResetFrom(string origin)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/radio/reset") { Headers = { { "Origin", origin } } };
            return (await _http.SendAsync(request)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.Forbidden, await ResetFrom("https://evil.example"));
        Assert.Equal(HttpStatusCode.Forbidden, await ResetFrom("null"));
        Assert.Equal(HttpStatusCode.NoContent, await ResetFrom("http://localhost"));
    }

    [Fact]
    public async Task TheBrainsToolsDifferAndOtherClientsKeepTheirs()
    {
        async Task<McpClient> Connect(string path) => await McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(_http.BaseAddress!, path) }, _http));
        static bool Say(IEnumerable<McpClientTool> tools) =>
            tools.Single(t => t.Name == "update_atc_state").JsonSchema.GetProperty("properties").TryGetProperty("say", out _);

        await using var brain = await Connect(RadioTools.Path);
        await using var other = await Connect("/mcp");
        var brainTools = await brain.ListToolsAsync();
        var otherTools = await other.ListToolsAsync();
        Assert.Equal(["check_runway_clear", "find_available_gates", "get_airport_info", "get_nearby_traffic", "get_taxi_route", "get_weather",
            "load_simbrief_plan", "update_atc_state"], brainTools.Select(t => t.Name).Order());
        Assert.Equal(RadioTools.Hidden.Order(), otherTools.Select(t => t.Name).Except(brainTools.Select(t => t.Name)).Order());
        Assert.Equal((false, true), (Say(brainTools), Say(otherTools)));
        Assert.Null(brain.ServerInstructions);
        Assert.NotNull(other.ServerInstructions);
        Assert.NotEqual(true, (await brain.CallToolAsync("update_atc_state", new Dictionary<string, object?> { ["controller"] = "Warsaw Delivery" })).IsError);
        Assert.Equal("Warsaw Delivery", (await StateAsync()).GetProperty("controller").GetString());
    }

    [Fact]
    public async Task WithoutTheRadioTheChatClientStaysInCharge()
    {
        await using var server = Server(("OpenAtc:Web", "false"));
        var radio = server.Services.GetRequiredService<RadioSession>();
        Assert.False(radio.Active);
        Assert.Null(radio.Brain);
        Assert.Contains("start-radio.bat", (await server.CreateClient().GetFromJsonAsync<JsonElement>("/radio/state")).GetProperty("problem").GetString());
    }
}

public sealed class BrainTests
{
    [Theory]
    [InlineData("LOT 123, roger", "LOT 123, roger")]
    [InlineData(" \"LOT 123, roger\"\n", "LOT 123, roger")]
    [InlineData("<think>Ground or Tower?</think>\nLOT 123, **roger**", "LOT 123, roger")]
    [InlineData("LOT 123, roger\n\n[ATC_CONTEXT]\n{}", "LOT 123, roger")]
    [InlineData("[static - no response on 122.800]", "[static - no response on 122.800]")]
    [InlineData("[no transmission]", null)]
    [InlineData("(nothing to say)", null)]
    [InlineData("[ATC_EVENT] Airborne", null)]
    [InlineData("...", null)]
    [InlineData(null, null)]
    public void KeepsOnlyTheTransmission(string? written, string? transmitted) => Assert.Equal(transmitted, RadioReply.Clean(written));

    [Fact]
    public void ExtraRequestFieldsKeepTheirTypes()
    {
        var configuration = new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(
            """{"Extra":{"thinking":{"type":"disabled"},"top_k":20,"p":0.5,"stream":false,"stop":["a","b"]}}"""))).Build();
        Assert.Equal("""{"p":0.5,"stop":["a","b"],"stream":false,"thinking":{"type":"disabled"},"top_k":20}""",
            ApiOptions.ToJson(configuration.GetSection("Extra"))!.ToJsonString());
        Assert.Null(ApiOptions.ToJson(configuration.GetSection("Missing")));
    }

    [Fact]
    public void ReadsWhatClaudeCodePrints()
    {
        var claude = new ClaudeCli(new() { Model = "sonnet" });
        Assert.Equal(new CliAnswer("s1", "LOT 123, roger", null),
            claude.Read("""{"type":"result","subtype":"success","is_error":false,"result":"LOT 123, roger","session_id":"s1"}"""));
        Assert.Equal("Invalid API key", claude.Read("""{"type":"result","subtype":"success","is_error":true,"result":"Invalid API key","session_id":"s1"}""").Error);
        Assert.NotNull(claude.Read("").Error);

        var arguments = claude.Arguments(new("p.md", "http://x", "c.json"), "s1", "hi").ToList();
        Assert.Equal("s1", arguments[arguments.IndexOf("--resume") + 1]);
        // No tool of its own.
        Assert.Equal("", arguments[arguments.IndexOf("--tools") + 1]);
        Assert.DoesNotContain("--resume", claude.Arguments(new("p.md", "http://x", "c.json"), null, "hi"));
    }

    [Fact]
    public void ReadsWhatCodexPrints()
    {
        const string start = """{"type":"thread.started","thread_id":"t1"}""" + "\n";
        var codex = new CodexCli(new());
        Assert.Equal(new CliAnswer("t1", "LOT 123, roger", null), codex.Read(start
            + """{"type":"item.completed","item":{"id":"0","type":"agent_message","text":"Let me check."}}""" + "\n{not json\n"
            + """{"type":"item.completed","item":{"id":"1","type":"mcp_tool_call","tool":"get_taxi_route"}}""" + "\n"
            + """{"type":"item.completed","item":{"id":"2","type":"agent_message","text":"LOT 123, roger"}}""" + "\n"
            + """{"type":"turn.completed","usage":{}}"""));
        Assert.Equal("limit reached", codex.Read(start + """{"type":"turn.failed","error":{"message":"limit reached"}}""").Error);
        Assert.Equal(["exec", "resume"], codex.Arguments(new("p.md", "http://x"), "t1", "hi").Take(2));
        Assert.Equal(["t1", "-"], codex.Arguments(new("p.md", "http://x"), "t1", "hi").TakeLast(2));
    }

    [Fact]
    public void ReadsWhatAgyPrints()
    {
        var agy = new AgyCli(new() { Model = "gemini-4-hydrogen-low", Effort = "low" });
        Assert.False(agy.UsesStdin);
        Assert.Equal(new CliAnswer("c1", "LOT 123, roger\n", null), agy.Read(
            """{"conversation_id":"c1","status":"SUCCESS","response":"LOT 123, roger\n","duration_seconds":1.2,"num_turns":1}"""));
        Assert.Equal("no quota", agy.Read(
            """{"conversation_id":"","status":"ERROR","response":"","error":"no quota"}""").Error);
        Assert.NotNull(agy.Read("").Error);

        var folder = Directory.CreateTempSubdirectory("openatc-agy-test");
        try
        {
            var setup = agy.Prepare(folder.FullName, "# Rules", "http://127.0.0.1:5210/radio/mcp");
            Assert.Equal("# Rules", File.ReadAllText(setup.PromptFile));
            Assert.Contains("http://127.0.0.1:5210/radio/mcp", File.ReadAllText(setup.ConfigFile!));
            Assert.True(File.Exists(Path.Combine(folder.FullName, ".agents", "plugins", "openatc", "plugin.json")));

            var first = agy.Arguments(setup, null, "Tower, LOT 123").ToList();
            Assert.DoesNotContain("--resume", first);
            Assert.Equal(["-p", "Tower, LOT 123"], first.TakeLast(2));
            Assert.Equal("gemini-4-hydrogen-low", first[first.IndexOf("--model") + 1]);
            Assert.Equal("low", first[first.IndexOf("--effort") + 1]);

            var resumed = agy.Arguments(setup, "c1", "Readback").ToList();
            Assert.Equal("c1", resumed[resumed.IndexOf("--resume") + 1]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static IServiceProvider Services(HttpMessageHandler handler, Action<OpenAtcOptions> configure) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("OpenAtc:Mode", "Mock").UseSetting("OpenAtc:Voice:Enabled", "false")
            .ConfigureTestServices(s =>
            {
                var options = new OpenAtcOptions { Mode = SimMode.Mock, Web = true };
                configure(options);
                s.RemoveAll<OpenAtcOptions>().AddSingleton(options);
                s.ConfigureHttpClientDefaults(c => c.ConfigurePrimaryHttpMessageHandler(() => handler));
            })).Services;

    private sealed class Handler(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(string Path, string Body, AuthenticationHeaderValue? Key)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (Requests) Requests.Add((request.RequestUri!.AbsolutePath, body, request.Headers.Authorization));
            return answer(request, body);
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task TheDirectApiRunsToolsItselfAndRemembersTheRadio()
    {
        var answers = new Queue<HttpResponseMessage>([
            Json("busy", HttpStatusCode.ServiceUnavailable),
            Json("""
                {"choices":[{"message":{"role":"assistant","content":null,"reasoning_content":"hmm","tool_calls":[
                  {"id":"c1","type":"function","function":{"name":"update_atc_state","arguments":"{\"controller\":\"Warsaw Delivery\",\"phase\":\"CLEARANCE\",\"squawk\":\"4271\"}"}},
                  {"id":"c2","type":"function","function":{"name":"start_new_flight","arguments":""}},
                  {"id":"c3","type":"function","function":{"name":"update_atc_state","arguments":"{\"phase\":\"NONSENSE\"}"}}]}}]}
                """),
            Json("""{"choices":[{"message":{"role":"assistant","content":"LOT 123, squawk 4271"}}]}"""),
            Json("""{"choices":[{"message":{"role":"assistant","content":"LOT 123, readback correct"}}]}"""),
            Json("""{"error":{"message":"Insufficient balance"}}""", HttpStatusCode.PaymentRequired),
        ]);
        var handler = new Handler((_, _) => answers.Dequeue());
        var services = Services(handler, o => o.Brain = new()
        {
            Type = BrainKind.Api,
            Api = new() { BaseUrl = "https://api.example/v1/", Model = "m", ApiKey = "secret", ExtraBody = new() { ["thinking"] = new JsonObject { ["type"] = "disabled" } } },
        });
        var brain = Brains.Create(services)!;
        const string context = """{"radio_status":"OK","phraseology":{"style":"FAA"}}""";

        Assert.Equal("LOT 123, squawk 4271", await brain.ReplyAsync(new("Delivery, LOT 123", context), default));
        Assert.Equal("4271", services.GetRequiredService<AtcStateMachine>().Snapshot().State.Squawk);
        Assert.Equal(FlightPhase.CLEARANCE, services.GetRequiredService<AtcStateMachine>().Snapshot().State.Phase);
        Assert.All(handler.Requests, r => Assert.Equal(("/v1/chat/completions", "secret"), (r.Path, r.Key!.Parameter)));

        var first = JsonNode.Parse(handler.Requests[0].Body)!;
        Assert.Equal("disabled", first["thinking"]!["type"]!.ToString());
        var tools = first["tools"]!.AsArray().Select(t => t!["function"]!).ToDictionary(t => t["name"]!.ToString());
        Assert.Empty(tools.Keys.Intersect(RadioTools.Hidden));
        Assert.Equal(8, tools.Count);
        var parameters = tools["update_atc_state"]["parameters"]!["properties"]!.AsObject();
        Assert.False(parameters.ContainsKey("say"));
        Assert.True(parameters.ContainsKey("handoff_frequency"));
        var rules = first["messages"]![0]!["content"]!.ToString();
        Assert.Contains("# Controller rules", rules);
        Assert.Equal((true, false), (rules.Contains(FirstLine("phraseology-faa.md")), rules.Contains(FirstLine("phraseology-icao.md"))));

        var second = JsonNode.Parse(handler.Requests[2].Body)!["messages"]!.AsArray();
        // Providers check that the model's own message comes back untouched.
        Assert.Equal("hmm", second[2]!["reasoning_content"]!.ToString());
        Assert.Contains("\"applied\":true", second[3]!["content"]!.ToString());
        Assert.Contains("no tool start_new_flight", second[4]!["content"]!.ToString());
        Assert.Contains("error", second[5]!["content"]!.ToString());

        Assert.Equal("LOT 123, readback correct", await brain.ReplyAsync(new("Squawk 4271", context), default));
        var third = JsonNode.Parse(handler.Requests[3].Body)!["messages"]!.AsArray();
        Assert.Equal(2, third.Count);
        Assert.Contains("Pilot: Delivery, LOT 123\nATC: LOT 123, squawk 4271", third[0]!["content"]!.ToString());

        brain.Reset();
        var refusal = await Assert.ThrowsAsync<BrainException>(() => brain.ReplyAsync(new("Hello", context), default));
        Assert.Contains("Insufficient balance", refusal.Message);
        Assert.DoesNotContain("secret", refusal.Message);
        Assert.DoesNotContain("Radio so far", JsonNode.Parse(handler.Requests[4].Body)!["messages"]![0]!["content"]!.ToString());

        string FirstLine(string file) => File.ReadLines(Path.Combine(new AtcPrompts().Folder!, file)).First();
    }

    [Theory]
    [InlineData("", "https://api.example", "k", "Model")]
    [InlineData("m", "https://api.example", "", "key")]
    [InlineData("m", "api.example", "k", "BaseUrl")]
    [InlineData("m", "http://127.0.0.1:1234/v1", "", null)]
    public void AnIncompleteApiSetupIsExplained(string model, string url, string key, string? mentioned)
    {
        var services = Services(new Handler((_, _) => throw new InvalidOperationException()),
            o => o.Brain = new() { Type = BrainKind.Api, Api = new() { Model = model, BaseUrl = url, ApiKey = key } });
        var problem = Brains.Create(services)!.Problem;
        if (mentioned is null) Assert.Null(problem);
        else Assert.Contains(mentioned, problem);
    }

    [Fact]
    public async Task OpenCodeIsAskedInOneSessionPerFlight()
    {
        static string Event(string session, string type, string data) => $$$"""data: {"type":"session.{{{type}}}","data":{"sessionID":"{{{session}}}",{{{data}}}}}""" + "\n\n";
        static string Reply(string session, string text) => Event(session, "step.started", "\"agent\":\"atc\"")
            + Event(session, "text.ended", $"\"text\":\"{text}\"") + Event(session, "step.ended", "\"finish\":\"stop\"") + Event(session, "execution.succeeded", "\"x\":1");
        var sessions = 0;
        var fail = false;
        var handler = new Handler((request, _) => request.RequestUri!.AbsolutePath switch
        {
            // The pilot's other OpenCode chats are on the same stream.
            "/api/event" => new(HttpStatusCode.OK)
            {
                Content = new StringContent("data: {\"type\":\"server.connected\",\"data\":{}}\n\n" + Reply("other", "Your code is ready.")
                    + (fail ? Event($"s{sessions}", "execution.failed", "\"error\":{\"message\":\"limit reached\"}") : Reply($"s{Math.Max(sessions, 1)}", "LOT 123, roger"))),
            },
            "/api/session" => Json($$$"""{"data":{"id":"s{{{++sessions}}}"}}"""),
            _ => Json("""{"data":{}}"""),
        });
        var brain = Brains.Create(Services(handler, o =>
        {
            (o.OpenCodeUrl, o.OpenCodeDirectory) = ("http://127.0.0.1:9", "C:/prompts");
            o.Brain = new() { Type = BrainKind.OpenCode, OpenCode = new() { Model = "opencode-go/deepseek/flash#low" } };
        }))!;

        Assert.Equal("LOT 123, roger", await brain.ReplyAsync(new("Hello", "{}"), default));
        Assert.Equal("LOT 123, roger", await brain.ReplyAsync(new("Hello", "{}"), default));
        var created = JsonNode.Parse(Assert.Single(handler.Requests, r => r.Path == "/api/session").Body)!;
        Assert.Equal("""{"providerID":"opencode-go","id":"deepseek/flash","variant":"low"}""", created["model"]!.ToJsonString());
        Assert.Equal(("atc", "C:/prompts"), (created["agent"]!.ToString(), created["location"]!["directory"]!.ToString()));
        Assert.Equal(2, handler.Requests.Count(r => r.Path == "/api/session/s1/prompt"));
        fail = true;
        Assert.Contains("limit reached", (await Assert.ThrowsAsync<BrainException>(() => brain.ReplyAsync(new("Hello", "{}"), default))).Message);
    }

    [Fact]
    public async Task ACommandLineProgramGetsTheCallOnItsInputAndIsStoppedWhenNobodyWaits()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("openatc test ");
        try
        {
            // Like the ones npm installs: a batch file in a folder with a space. It answers only one call.
            var program = Path.Combine(folder.FullName, "fake claude.cmd");
            await File.WriteAllTextAsync(program, """
                @echo off
                findstr /C:"Tower, LOT 123" >nul || ping -n 60 127.0.0.1 >nul
                echo {"type":"result","is_error":false,"result":"LOT 123, roger","session_id":"s1"}
                """);
            var brain = Brains.Create(Services(new Handler((_, _) => throw new InvalidOperationException()),
                o => o.Brain = new() { Type = BrainKind.Claude, Claude = new() { Command = program } }))!;
            Assert.Null(brain.Problem);
            Assert.Equal("LOT 123, roger", await brain.ReplyAsync(new("Tower, LOT 123", "{}"), default));

            using var impatient = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => brain.ReplyAsync(new("Say again", "{}"), impatient.Token).WaitAsync(TimeSpan.FromSeconds(15)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void AMissingProgramIsExplained()
    {
        var brain = Brains.Create(Services(new Handler((_, _) => throw new InvalidOperationException()),
            o => o.Brain = new() { Type = BrainKind.Codex, Codex = new() { Command = "no-such-program" } }))!;
        Assert.Contains("Brain:Codex:Command", brain.Problem);
    }

    [Fact]
    public void TheExampleConfigurationIsValid()
    {
        var options = new ConfigurationBuilder().AddJsonFile(Repository.Find(Path.Combine("config", "openatc.example.json"))!).Build()
            .GetSection(OpenAtcOptions.Section).Get<OpenAtcOptions>()!;
        var defaults = new OpenAtcOptions();
        Assert.Equal((defaults.Brain.Type, defaults.Brain.TimeoutSeconds, defaults.Brain.Api.BaseUrl, defaults.Brain.Claude.Model, defaults.Brain.Claude.Effort, defaults.Brain.Codex.Effort, defaults.Brain.Agy.Model, defaults.Brain.Agy.Effort),
            (options.Brain.Type, options.Brain.TimeoutSeconds, options.Brain.Api.BaseUrl, options.Brain.Claude.Model, options.Brain.Claude.Effort, options.Brain.Codex.Effort, options.Brain.Agy.Model, options.Brain.Agy.Effort));
    }
}
