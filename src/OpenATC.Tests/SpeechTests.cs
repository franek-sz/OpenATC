using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenATC.Server;
using OpenATC.Server.Navigation;
using OpenATC.Server.Radio;
using OpenATC.Server.Services;
using OpenATC.Server.Speech;
using OpenATC.Server.Voice;

namespace OpenATC.Tests;

/// <summary>Stands in for microphone, buttons and speech model.</summary>
internal sealed class FakeSpeech : ISpeechRecognizer, IMicrophone, IButtonWatcher
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"openatc-test-{Guid.NewGuid():N}", "openatc.json");
    public IReadOnlyList<string> Models => ["fake"];
    public string? Problem { get; set; }
    public bool Warm { get; private set; }
    public IReadOnlyList<string> Devices => ["Desk microphone", "Headset"];
    public IReadOnlyList<string> Controllers => ["Throttle"];
    public event Action? Pressed;
    public event Action? Released;

    public string Words { get; set; } = "Warsaw Delivery, LOT 123, radio check";
    public float Loudness { get; set; } = 0.1f;
    public string? Broken { get; set; }
    public ConcurrentQueue<(AudioClip Speech, SpeechHints Hints)> Transcribed { get; } = [];
    public PttBinding Bound { get; private set; } = new();
    public TaskCompletionSource<PttBinding?> Capture { get; } = new();
    public SemaphoreSlim Recording { get; } = new(0);

    public void Prepare() { }

    public void KeepWarm(bool warm) => Warm = warm;

    public Task<string?> TranscribeAsync(AudioClip speech, SpeechHints hints, CancellationToken cancellationToken)
    {
        Transcribed.Enqueue((speech, hints));
        return Words == "service down" ? throw new SpeechException("The service is down.") : Task.FromResult(Transcript.Clean(Words));
    }

    public async Task<AudioClip> RecordAsync(Action<float> heard, CancellationToken released)
    {
        if (Broken is not null) throw new SpeechException(Broken);
        heard(Loudness);
        Recording.Release();
        await Task.Delay(Timeout.Infinite, released).ContinueWith(_ => { }, TaskScheduler.Default);
        return new([.. Enumerable.Range(0, 16000).Select(i => Loudness * MathF.Sin(i * 0.2f))], 16000);
    }

    public void Use(PttBinding binding) => Bound = binding;
    public Task<PttBinding?> CaptureAsync(CancellationToken cancellationToken) => Capture.Task.WaitAsync(cancellationToken);
    public void Press() => Pressed?.Invoke();
    public void Release() => Released?.Invoke();

    public IWebHostBuilder Install(IWebHostBuilder builder) => builder.ConfigureTestServices(s => s
        .RemoveAll<ISpeechRecognizer>().AddSingleton<ISpeechRecognizer>(this)
        .RemoveAll<IMicrophone>().AddSingleton<IMicrophone>(this)
        .RemoveAll<IButtonWatcher>().AddSingleton<IButtonWatcher>(this)
        .RemoveAll<SettingsFile>().AddSingleton(new SettingsFile(Path)));
}

public sealed class PushToTalkTests : IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private readonly FakeSpeech _speech = new();
    private readonly WebApplicationFactory<Program> _server;
    private readonly HttpClient _http;
    private readonly RadioSession _radio;
    private readonly RadioSession.Subscription _changes;
    private readonly OpenAtcOptions _options;

    public PushToTalkTests()
    {
        _server = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("OpenAtc:Mode", "Mock").UseSetting("OpenAtc:Web", "true").UseSetting("OpenAtc:Voice:Enabled", "false")
                .UseSetting("OpenAtc:Stt:MinimumDurationMs", "50").UseSetting("OpenAtc:Stt:Ptt:Kind", "Key").UseSetting("OpenAtc:Stt:Ptt:Key", "F13")
                // Whatever the developer flies with: the server reads config/openatc.json here too.
                .UseSetting("OpenAtc:Stt:Enabled", "true").UseSetting("OpenAtc:Stt:AutoTransmit", "true").UseSetting("OpenAtc:Stt:KeepMicWarm", "false");
            _speech.Install(b).ConfigureTestServices(s => s.AddSingleton<IAtcBrain, FakeBrain>());
        });
        _http = _server.CreateClient();
        _radio = _server.Services.GetRequiredService<RadioSession>();
        _options = _server.Services.GetRequiredService<OpenAtcOptions>();
        _changes = _radio.Subscribe();
    }

    public async Task InitializeAsync()
    {
        while (_speech.Bound.Key != "F13") await Task.Delay(10).WaitAsync(Patience);
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        if (Directory.Exists(Path.GetDirectoryName(_speech.Path))) Directory.Delete(Path.GetDirectoryName(_speech.Path)!, true);
    }

    private async Task HoldAsync(int milliseconds)
    {
        _speech.Press();
        Assert.True(await _speech.Recording.WaitAsync(Patience));
        await Task.Delay(milliseconds);
        _speech.Release();
    }

    /// <summary>The next change that is not just the microphone's or the status.</summary>
    private async Task<RadioChange> NextAsync()
    {
        using var limit = new CancellationTokenSource(Patience);
        while (true)
            if (await _changes.Changes.ReadAsync(limit.Token) is { Event: "entry" or "draft" or "hint" } change) return change;
    }

    private async Task<MicrophonePhase> PhaseAsync() =>
        Enum.Parse<MicrophonePhase>((await _http.GetFromJsonAsync<JsonElement>("/radio/state")).GetProperty("microphone").GetProperty("phase").GetString()!);

    private async Task UntilIdleAsync()
    {
        while (_radio.PilotTalking) await Task.Delay(10).WaitAsync(Patience);
    }

    [Fact]
    public async Task HoldingTheButtonMakesACall()
    {
        _speech.Words = " Warsaw Delivery, [NOISE] LOT 123,  radio check ";
        _speech.Press();
        Assert.True(await _speech.Recording.WaitAsync(Patience));
        // ATC must not start talking over the pilot.
        Assert.True(_radio.Busy);
        Assert.Equal(MicrophonePhase.Recording, await PhaseAsync());
        await Task.Delay(100);
        _speech.Release();

        var call = Assert.IsType<RadioEntry>((await NextAsync()).Data);
        Assert.Equal((RadioEntryKind.Pilot, "Warsaw Delivery, LOT 123, radio check"), (call.Kind, call.Text));
        Assert.Equal(RadioEntryKind.Atc, Assert.IsType<RadioEntry>((await NextAsync()).Data).Kind);
        await UntilIdleAsync();
        Assert.Equal(MicrophonePhase.Idle, await PhaseAsync());
    }

    [Fact]
    public async Task ATapAndSilenceAreNotCalls()
    {
        _options.Stt.MinimumDurationMs = 5000;
        await HoldAsync(1);
        await UntilIdleAsync();
        _options.Stt.MinimumDurationMs = 1;
        _speech.Loudness = 0.0005f;
        await HoldAsync(50);
        // The tap left nothing behind, not even a hint.
        Assert.Contains("Nothing was heard", Assert.IsType<string>((await NextAsync()).Data));
        Assert.Empty(_speech.Transcribed);

        _speech.Loudness = 0.1f;
        _speech.Words = "[BLANK_AUDIO]";
        await HoldAsync(50);
        Assert.Equal("hint", (await NextAsync()).Event);
        await UntilIdleAsync();
        Assert.Empty(_radio.Transcript);
    }

    [Fact]
    public async Task AStuckButtonIsCutOffAndTheCallStillMade()
    {
        _options.Stt.MaxDurationSeconds = 1;
        _speech.Press();
        Assert.Contains("cut off after 1 second", Assert.IsType<string>((await NextAsync()).Data));
        Assert.Equal(_speech.Words, Assert.IsType<RadioEntry>((await NextAsync()).Data).Text);
        _speech.Release();
        await UntilIdleAsync();
    }

    [Fact]
    public async Task WordsCanBeCheckedBeforeSending()
    {
        _options.Stt.AutoTransmit = false;
        await HoldAsync(100);
        Assert.Equal(new RadioChange("draft", _speech.Words), await NextAsync());
        await UntilIdleAsync();
        Assert.Empty(_radio.Transcript);
    }

    [Fact]
    public async Task ProblemsAreToldAndDoNotBlockTheNextCall()
    {
        _speech.Broken = "No microphone.";
        _speech.Press();
        Assert.Equal(new RadioChange("hint", "No microphone."), await NextAsync());
        await UntilIdleAsync();

        _speech.Broken = null;
        _speech.Problem = "Not installed.";
        Assert.Contains("Not installed.", await (await _http.PostAsync("/radio/ptt/start", null)).Content.ReadAsStringAsync());

        _speech.Problem = null;
        var words = _speech.Words;
        _speech.Words = "service down";
        await HoldAsync(100);
        Assert.Equal(new RadioChange("hint", "The service is down."), await NextAsync());
        await UntilIdleAsync();

        _speech.Words = words;
        Assert.Equal(HttpStatusCode.NoContent, (await _http.PostAsync("/radio/ptt/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsync("/radio/ptt/start", null)).StatusCode);
        await Task.Delay(100);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.PostAsync("/radio/ptt/stop", null)).StatusCode);
        Assert.Equal("entry", (await NextAsync()).Event);
    }

    [Fact]
    public async Task ChoicesAreUsedAndSaved()
    {
        var binding = new PttBinding { Kind = PttKind.Joystick, DeviceId = "VID_1&PID_2", DeviceName = "Throttle", Button = 12 };
        _speech.Capture.SetResult(binding);
        var bound = await (await _http.PostAsync("/radio/ptt/bind", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((true, "Throttle button 12"), (bound.GetProperty("bound").GetBoolean(), bound.GetProperty("ptt").GetString()));
        Assert.Equal(binding, _speech.Bound);
        Assert.False(_speech.Warm);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.PostAsJsonAsync("/radio/stt", new { inputDevice = "Headset", autoTransmit = false, keepMicWarm = true })).StatusCode);
        Assert.True(_speech.Warm);

        var saved = Saved();
        Assert.True(saved.KeepMicWarm);
        Assert.Equal((binding, "Headset", false, true), (saved.Ptt, saved.InputDevice, saved.AutoTransmit, saved.Enabled));

        await _http.PostAsync("/radio/ptt/unbind", null);
        Assert.Equal((PttKind.None, PttKind.None), (_speech.Bound.Kind, Saved().Ptt.Kind));

        await _http.PostAsJsonAsync("/radio/stt", new { enabled = false });
        // Turned off, nothing listens any more.
        Assert.False(_speech.Warm);
        Assert.False((await _http.GetFromJsonAsync<JsonElement>("/radio/state")).TryGetProperty("microphone", out _));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsync("/radio/ptt/start", null)).StatusCode);

        // Read back the way OpenATC does when it starts.
        SttOptions Saved() => new ConfigurationBuilder().AddJsonFile(_speech.Path).Build().GetSection("OpenAtc:Stt").Get<SttOptions>()!;
    }

    [Fact]
    public async Task TheMicrophoneCanBeTestedWithoutCallingAtc()
    {
        var result = await (await _http.PostAsync("/radio/stt/test", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(_speech.Words, result.GetProperty("text").GetString());
        Assert.Empty(_radio.Transcript);
    }

    [Fact]
    public async Task OtherSitesCannotOpenTheMicrophone()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/radio/ptt/start") { Headers = { { "Origin", "https://evil.example" } } };
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendAsync(request)).StatusCode);
        Assert.Equal(MicrophonePhase.Idle, await PhaseAsync());
    }
}

public sealed class SpeechAudioFilterTests
{
    private const int Rate = 16000;

    private static AudioClip Tone(double hz, double loudness, double seconds = 1) =>
        new([.. Enumerable.Range(0, (int)(Rate * seconds)).Select(i => (float)(loudness * Math.Sin(2 * Math.PI * hz * i / Rate)))], Rate);

    private static double Loudness(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (var s in samples) sum += s * s;
        return Math.Sqrt(sum / samples.Length);
    }

    [Theory]
    [InlineData(30, 0, 0.2)]
    [InlineData(300, 0.95, 1.02)]
    [InlineData(3000, 0.98, 1.02)]
    public void RumbleGoesAndTheVoiceStays(double hz, double least, double most)
    {
        var tone = Tone(hz, 0.3);
        // The filter needs a moment to settle.
        Assert.InRange(Loudness(SpeechAudioFilter.CutRumble(tone).Samples.AsSpan(4000)) / Loudness(tone.Samples.AsSpan(4000)), least, most);
    }

    [Theory]
    [InlineData(0.01)]
    [InlineData(0.1)]
    [InlineData(0.6)]
    public void QuietAndLoudVoicesComeOutAlike(double loudness)
    {
        var speech = SpeechAudioFilter.Prepare(Tone(440, loudness))!;
        Assert.InRange(Loudness(speech.Samples.AsSpan(Rate / 2, Rate / 4)), 0.1, 0.13);
        Assert.All(speech.Samples, s => Assert.InRange(s, -1, 1));
    }

    [Fact]
    public void SpeechGetsSilenceAroundIt()
    {
        var speech = SpeechAudioFilter.Prepare(Tone(440, 0.1))!;
        var padding = (int)(SpeechAudioFilter.Padding.TotalSeconds * Rate);
        Assert.Equal(Rate + 2 * padding, speech.Samples.Length);
        Assert.All(speech.Samples[..padding].Concat(speech.Samples[^padding..]), s => Assert.Equal(0, s));
        Assert.Contains(speech.Samples[padding..(padding + 100)], s => Math.Abs(s) > 0.01);
    }

    [Fact]
    public void ARoomOrAnEngineIsNotSpeech()
    {
        Assert.Null(SpeechAudioFilter.Prepare(Tone(440, 0.0005)));
        Assert.Null(SpeechAudioFilter.Prepare(new([], Rate)));
        // Louder than a quiet voice, but far below any.
        Assert.Null(SpeechAudioFilter.Prepare(new([.. Tone(8, 0.05).Samples], Rate)));
        // One word in a long pause is.
        Assert.NotNull(SpeechAudioFilter.Prepare(new([.. new float[Rate * 3], .. Tone(440, 0.02, 0.3).Samples, .. new float[Rate * 3]], Rate)));
    }
}

public sealed class RecordingBufferTests
{
    [Fact]
    public void ACallBeginsAQuarterSecondBeforeTheButton()
    {
        var buffer = new RecordingBuffer(1000);
        for (short i = 1; i <= 1000; i++) buffer.Add([i]);
        var heard = 0;
        buffer.Begin(_ => heard++);
        buffer.Add([1001, 1002]);
        var call = buffer.End().Samples.Select(s => (int)Math.Round(s * 32768)).ToList();
        Assert.Equal((252, 751, 1002, 1), (call.Count, call[0], call[^1], heard));

        // Nothing of one call is in the next, and nobody listens in between.
        buffer.Add([7]);
        buffer.Begin(_ => { });
        Assert.Single(buffer.End().Samples);
        Assert.Equal(1, heard);
    }
}

public sealed class FlightVocabularyTests
{
    private static readonly AirportLayout Krakow = new()
    {
        Icao = "EPKK", Name = "Kraków Balice", Latitude = 50, Longitude = 19,
        Runways = [Runway.FromCenter("07", "25", new(0, 0), 73, 2550, 60)],
        Frequencies = [new(FrequencyType.Tower, 123_255, "KRAKÓW TOWER"), new(FrequencyType.Ground, 118_105, "")],
    };

    [Fact]
    public void ExpectsTheNamesOfTheFlightButNoneOfItsNumbers()
    {
        var state = new AtcState { Callsign = "DLH4AB", Origin = "EPKK", Runway = "25", Squawk = "4251", Controller = new("Kraków Tower", 123_255) };
        var plan = new FlightPlan
        {
            Origin = "EPKK", Destination = "EDDF", Sid = "SOXER7G", Star = "KERAX4B",
            Fixes = [new("SOXER", 0, 0), new("OKG", 0, 0), new("50N20", 0, 0), new("RASPU", 0, 0)],
        };
        var hints = FlightVocabulary.Create(state, plan, [Krakow]);
        Assert.Equal(["Lufthansa", "Krakow Balice", "Krakow Tower", "Soxer", "Kerax", "Raspu"], hints.Words.Take(6));
        Assert.Contains("squawk", hints.Words);
        // A wrong readback must not be heard as the right one. And these characters would split a word or give it a weight.
        Assert.DoesNotContain(hints.Words, w => w.Any(c => char.IsDigit(c) || c is '/' or ':' || c > 127));
        Assert.Equal(hints.Words.Count, hints.Words.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        Assert.Contains("DLH4AB", hints.Description);
        Assert.Contains("Runways 07, 25.", hints.Description);
        Assert.DoesNotContain("4251", hints.Description);
    }

    [Fact]
    public void WorksBeforeAnythingIsKnown()
    {
        var hints = FlightVocabulary.Create(new(), null, []);
        Assert.Contains("QNH", hints.Words);
        Assert.DoesNotContain("Callsign", hints.Description);
    }

    [Theory]
    [InlineData("LOT 123", "Lot")]
    [InlineData("LOT123", "Lot")]
    [InlineData("Speedbird 9", "Speedbird")]
    [InlineData("Air France 12", "Air France")]
    [InlineData("SP-MCK", "")]
    [InlineData("N172SP", "")]
    public void KnowsTheAirlineOfACallsign(string callsign, string airline) => Assert.Equal(airline, RadioSpeechNormalizer.AirlineOf(callsign));
}

public sealed class ApiRecognizerTests
{
    private static readonly AudioClip Speech = new(new float[1600], 16000);
    private static readonly SpeechHints Hints = new(["Soxer"], "A pilot calling Warsaw Ground.");

    private readonly OpenAtcOptions _options = new();
    private HttpRequestMessage? _request;
    private string _body = "";

    public ApiRecognizerTests()
    {
        _options.Stt.Api.BaseUrl = "https://speech.example/v1/";
        _options.Stt.Api.Model = "whisper-x";
        _options.Stt.Api.ApiKey = "secret";
    }

    private sealed class Service(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }

    private ApiRecognizer Answering(HttpStatusCode status, string answer) => new(new Service(async request =>
    {
        _request = request;
        _body = System.Text.Encoding.Latin1.GetString(await request.Content!.ReadAsByteArrayAsync());
        return new(status) { Content = new StringContent(answer) };
    }), _options, Microsoft.Extensions.Logging.Abstractions.NullLogger<ApiRecognizer>.Instance);

    [Fact]
    public async Task SendsTheSpeechWithWhatToExpect()
    {
        var text = await Answering(HttpStatusCode.OK, """{"text":" LOT 123, [noise] wilco "}""").TranscribeAsync(Speech, Hints, default);
        Assert.Equal("LOT 123, wilco", text);
        Assert.Equal("https://speech.example/v1/audio/transcriptions", _request!.RequestUri!.ToString());
        Assert.Equal("Bearer secret", _request.Headers.Authorization!.ToString());
        foreach (var part in new[] { "whisper-x", "A pilot calling Warsaw Ground.", "RIFF", "WAVEfmt", "name=\"file\"; filename=\"call.wav\"", "name=\"model\"", "name=\"prompt\"" }) Assert.Contains(part, _body);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "secret is wrong", "refused the API key")]
    [InlineData(HttpStatusCode.TooManyRequests, "", "limit")]
    [InlineData(HttpStatusCode.InternalServerError, "", "(500)")]
    [InlineData(HttpStatusCode.OK, "<html>", "did not answer")]
    [InlineData(HttpStatusCode.OK, "{}", "did not answer")]
    public async Task FailuresAreToldInPlainWords(HttpStatusCode status, string answer, string told)
    {
        var error = await Assert.ThrowsAsync<SpeechException>(() => Answering(status, answer).TranscribeAsync(Speech, Hints, default));
        Assert.Contains(told, error.Message);
        Assert.DoesNotContain("secret", error.Message);
    }

    [Fact]
    public void SaysWhatIsMissing()
    {
        var recognizer = Answering(HttpStatusCode.OK, "");
        Assert.Null(recognizer.Problem);
        _options.Stt.Api.ApiKey = "";
        Assert.Contains("ApiKey", recognizer.Problem);
        // A server on this computer needs none.
        _options.Stt.Api.BaseUrl = "http://127.0.0.1:8080/v1";
        Assert.Null(recognizer.Problem);
        _options.Stt.Api.Model = "";
        Assert.Contains("Stt:Api:Model", recognizer.Problem);
    }
}

public sealed class SettingsFileTests
{
    [Theory]
    // Replaces only the value, whatever case the name has, and keeps comments and the rest.
    [InlineData("""{ /* a */ "OpenAtc": { "stt": { "Model": "x", /* b */ "Threads": 2, }, "Url": "u" } }""",
        """{ /* a */ "OpenAtc": { "stt": { "Model": "new", /* b */ "Threads": 2, }, "Url": "u" } }""")]
    // Whatever is missing on the way is added.
    [InlineData("{\n  // a\n  \"OpenAtc\": {\n    \"Url\": \"u\" // b\n  }\n}",
        "{\n  // a\n  \"OpenAtc\": {\n    \"Stt\": {\n      \"Model\": \"new\"\n    },\n    \"Url\": \"u\" // b\n  }\n}")]
    [InlineData("{}", "{\n  \"OpenAtc\": {\n    \"Stt\": {\n      \"Model\": \"new\"\n    }\n  }}")]
    [InlineData("{\"OpenAtc\":{\"Stt\":null}}", "{\"OpenAtc\":{\"Stt\":{\n      \"Model\": \"new\"\n    }}}")]
    // A name on another level is not the one.
    [InlineData("""{"Stt":{"Model":"other"},"OpenAtc":{"Voice":{"Model":"other"},"Stt":{"Model":{"a":[1]}}}}""",
        """{"Stt":{"Model":"other"},"OpenAtc":{"Voice":{"Model":"other"},"Stt":{"Model":"new"}}}""")]
    public void ChangesOneValueAndNothingElse(string before, string after) =>
        Assert.Equal(after, SettingsFile.Set(before, ["OpenAtc", "Stt", "Model"], "new"));

    [Fact]
    public void AFileThatCannotBeReadIsLeftAlone()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "{ \"OpenAtc\": { \"Url\" }");
            Assert.Throws<IOException>(() => new SettingsFile(path).Save(("OpenAtc:Stt:Model", JsonValue.Create("x"))));
            Assert.Equal("{ \"OpenAtc\": { \"Url\" }", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public sealed class KeyNameTests
{
    [Theory]
    [InlineData("RightCtrl", 0xA3)]
    [InlineData("mouse4", 5)]
    [InlineData("F13", 0x7C)]
    [InlineData("A", 0x41)]
    [InlineData("nonsense", null)]
    [InlineData("", null)]
    public void NamesInTheConfigFileAreUnderstood(string name, int? key) => Assert.Equal(key, KeyNames.Parse(name));

    [Fact]
    public void EveryKeyThatCanBeBoundIsFoundAgain() =>
        Assert.All(Enumerable.Range(1, 254), key => Assert.Equal(key, KeyNames.Parse(KeyNames.Of(key))));
}
