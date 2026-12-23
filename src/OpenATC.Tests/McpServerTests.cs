using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenATC.Server.Voice;

namespace OpenATC.Tests;

/// <summary>Drives the real server over MCP, using the mock aircraft as the cockpit.</summary>
public sealed class McpServerTests : IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _server =
        new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseSetting("OpenAtc:Mode", "Mock")
            .ConfigureTestServices(s => s.RemoveAll<ITtsProvider>().AddSingleton<ITtsProvider>(Tts).AddSingleton<IAudioOutput>(Audio)));
    private static readonly FakeTts Tts = new();
    private static readonly FakeAudio Audio = new();
    private HttpClient _http = null!;
    private McpClient _mcp = null!;

    public async Task InitializeAsync()
    {
        _http = _server.CreateClient();
        _mcp = await McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(_http.BaseAddress!, "/mcp") }, _http));
    }

    public async Task DisposeAsync()
    {
        await _mcp.DisposeAsync();
        await _server.DisposeAsync();
    }

    private async Task<JsonElement> Call(string tool, Dictionary<string, object?>? args = null)
    {
        var result = await _mcp.CallToolAsync(tool, args);
        Assert.NotEqual(true, result.IsError);
        return JsonDocument.Parse(result.Content.OfType<TextContentBlock>().Single().Text).RootElement;
    }

    private async Task Tune(double com1) =>
        (await _http.PostAsJsonAsync("/mock/aircraft", new { com1 })).EnsureSuccessStatusCode();

    private async Task<string?> RadioStatus() => (await Call("get_atc_context")).GetProperty("radio_status").GetString();

    [Fact]
    public async Task HandoffIsGatedByTheCockpitRadio()
    {
        Assert.Equal(["check_runway_clear", "find_available_gates", "get_airport_info", "get_atc_context", "get_nearby_traffic", "get_taxi_route",
            "get_weather", "load_simbrief_plan", "speak_transmission", "start_new_flight", "update_atc_state"],
            (await _mcp.ListToolsAsync()).Select(t => t.Name).Order());

        var first = await Call("get_atc_context");
        Assert.Equal("CLR", first.GetProperty("first_contact").GetProperty("tuned_station_type").GetString());
        Assert.Equal("ICAO", first.GetProperty("phraseology").GetProperty("style").GetString());

        var update = await Call("update_atc_state", new()
        {
            ["controller"] = "Warsaw Delivery", ["phase"] = "CLEARANCE", ["origin"] = "EPWA",
            ["handoff_controller"] = "Warsaw Ground", ["handoff_frequency"] = 121.905,
        });
        Assert.True(update.GetProperty("applied").GetBoolean());
        Assert.Equal("121.905", update.GetProperty("atc_state").GetProperty("active_frequency").GetString());
        Assert.Equal("WRONG_PREVIOUS", await RadioStatus());

        await Tune(122.8);
        var unheard = await Call("get_atc_context");
        Assert.Equal("NO_RESPONSE", unheard.GetProperty("radio_status").GetString());
        // The model cannot leak what it is not told.
        Assert.DoesNotContain("121.9", unheard.GetRawText());
        Assert.DoesNotContain("Ground", unheard.GetRawText());

        await Tune(121.9);
        var ground = await Call("get_atc_context");
        Assert.Equal(("OK", "Warsaw Ground"),
            (ground.GetProperty("radio_status").GetString(), ground.GetProperty("you_are").GetString()));

        await Call("start_new_flight");
        Assert.True((await Call("get_atc_context")).TryGetProperty("first_contact", out _));
    }

    [Fact]
    public async Task LookupToolsUseTheAirportAndRespectTheGate()
    {
        var context = await Call("get_atc_context");
        Assert.Equal("118.305", context.GetProperty("frequencies").GetProperty("tower")[0].GetString());
        Assert.Equal("transition altitude 6500 ft", context.GetProperty("phraseology").GetProperty("transition").GetString());

        await Call("update_atc_state", new() { ["controller"] = "Warsaw Delivery" });
        Assert.Equal("B, A, A1", (await Call("get_taxi_route", new() { ["runway"] = "11" })).GetProperty("via").GetString());
        Assert.Equal("CLEAR", (await Call("check_runway_clear", new() { ["runway"] = "11" })).GetProperty("advice").GetString());
        Assert.Equal("TOO_SMALL", (await Call("find_available_gates", new() { ["gate"] = "4" })).GetProperty("requested").GetProperty("verdict").GetString());
        Assert.Equal(0, (await Call("get_nearby_traffic")).GetProperty("total").GetInt32());

        await Tune(122.8);
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
            { ("get_airport_info", []), ("get_nearby_traffic", []), ("find_available_gates", []), ("get_weather", []), ("check_runway_clear", new() { ["runway"] = "11" }) })
            Assert.DoesNotContain("121.9", (await Call(tool, args)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task OtherChatClientsHandTheirRepliesOver()
    {
        Assert.Contains("speak_transmission", _mcp.ServerInstructions);
        Assert.True((await Call("speak_transmission", new() { ["text"] = "LOT 123, taxi via A1" })).GetProperty("played").GetBoolean());
        Assert.True(Tts.Spoken.TryTake(out var spoken, TimeSpan.FromSeconds(10)));
        Assert.Equal("Lot one two three, taxi via Alpha one", spoken.Text);
        Assert.Contains("pl_PL", spoken.Voice.Model);

        var sample = await _http.PostAsJsonAsync("/voice/render", new { text = "runway 9", role = "Tower", airport = "KJFK" });
        Assert.Equal("RIFF"u8.ToArray(), (await sample.Content.ReadAsByteArrayAsync())[..4]);
        Assert.Contains("en_US", Tts.Spoken.Take().Voice.Model);

        // OpenCode is listened to, so it is not offered the tool and pays nothing for it.
        await using var listening = _server.WithWebHostBuilder(b => b.UseSetting("OpenAtc:OpenCodeUrl", "http://127.0.0.1:9"));
        var http = listening.CreateClient();
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp") }, http));
        Assert.DoesNotContain("speak_transmission", (await mcp.ListToolsAsync()).Select(t => t.Name));
        Assert.Null(mcp.ServerInstructions);
    }

    [Fact]
    public async Task RequestsForAnotherHostAreRefused()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/status") { Headers = { Host = "evil.example" } };
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await _http.SendAsync(request)).StatusCode);
    }
}
