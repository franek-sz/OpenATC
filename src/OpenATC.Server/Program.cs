using ModelContextProtocol.Server;
using OpenATC.Server;
using OpenATC.Server.Radio;
using OpenATC.Server.Services;
using OpenATC.Server.SimConnect;
using OpenATC.Server.Speech;
using OpenATC.Server.Tools;
using OpenATC.Server.Voice;

// appsettings.json sits next to the executable, whatever folder the service is started from.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

if (Repository.Find(Path.Combine("config", "openatc.json")) is { } configFile) builder.Configuration.AddJsonFile(configFile, optional: false);
// Environment and command line stay stronger than the config file.
builder.Configuration.AddEnvironmentVariables().AddCommandLine(args);

var options = builder.Configuration.GetSection(OpenAtcOptions.Section).Get<OpenAtcOptions>() ?? new OpenAtcOptions();
options.Brain.Api.ExtraBody = ApiOptions.ToJson(builder.Configuration.GetSection($"{OpenAtcOptions.Section}:Brain:Api:ExtraBody")) as System.Text.Json.Nodes.JsonObject;
builder.WebHost.UseUrls(options.Url);

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<AtcStateMachine>();
builder.Services.AddSingleton<AirportDirectory>();
builder.Services.AddSingleton(EnrouteCenters.Load());
builder.Services.AddSingleton<EventWatcher>();
builder.Services.AddHostedService<WatcherService>();
builder.Services.AddHttpClient<OpenCodeClient>(http => http.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHttpClient(nameof(OpenATC), http =>
{
    http.Timeout = TimeSpan.FromSeconds(20);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenATC/1.0");
});
builder.Services.AddSingleton(s => new SimBriefClient(s.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(OpenATC))));
builder.Services.AddSingleton(s => new WeatherClient(s.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(OpenATC)), TimeProvider.System));
builder.Services.AddSingleton<AtcPrompts>();
builder.Services.AddSingleton<RadioSession>();
builder.Services.AddHostedService(s => s.GetRequiredService<RadioSession>());
builder.Services.AddSingleton<RadioReport>();
builder.Services.AddSingleton(SettingsFile.Default());
if (options.Stt.Provider == SttProvider.Api) builder.Services.AddSingleton<ISpeechRecognizer, ApiRecognizer>();
else builder.Services.AddSingleton<ISpeechRecognizer, SherpaRecognizer>();
builder.Services.AddHttpClient(nameof(ApiRecognizer), http => http.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddSingleton<FlightVocabulary>();
builder.Services.AddSingleton<IMicrophone, WindowsMicrophone>();
builder.Services.AddSingleton<IButtonWatcher, RawInputButtons>();
builder.Services.AddSingleton<PushToTalk>();
builder.Services.AddHostedService(s => s.GetRequiredService<PushToTalk>());
// The time limit of a reply is the radio's to set.
builder.Services.AddHttpClient(nameof(OpenAiCompatibleBrain), http => http.Timeout = Timeout.InfiniteTimeSpan);
var mcp = builder.Services.AddMcpServer().WithHttpTransport(o => o.ConfigureSessionOptions = RadioTools.Configure).WithTools<AtcTools>().WithTools<LookupTools>();

if (options.Voice.Enabled)
{
    builder.Services.AddSingleton(VoiceCatalog.Load());
    builder.Services.AddSingleton<ITtsProvider, PiperTts>();
    if (OperatingSystem.IsWindows()) builder.Services.AddSingleton<ITtsProvider, WindowsTts>();
    builder.Services.AddSingleton<IAudioOutput, WindowsAudioOutput>();
    builder.Services.AddSingleton<RadioVoice>();
    builder.Services.AddHostedService(s => s.GetRequiredService<RadioVoice>());
    if (options.ListensToOpenCode)
    {
        builder.Services.AddHostedService<OpenCodeListener>();
    }
    else
    {
        // Another chat client has to hand its replies over itself.
        mcp.WithTools<VoiceTools>();
        builder.Services.AddSingleton<HandedOverReplies>();
        builder.Services.Configure<McpServerOptions>(o => o.ServerInstructions = VoiceTools.Instructions);
    }
}

if (!options.Voice.Enabled || options.ListensToOpenCode)
    builder.Services.PostConfigure<McpServerOptions>(VoiceTools.HideSay);

if (options.Mode == SimMode.Mock)
{
    builder.Services.AddSingleton<MockSimConnectClient>();
    builder.Services.AddSingleton<ISimConnectClient>(s => s.GetRequiredService<MockSimConnectClient>());
}
else
{
    builder.Services.AddSingleton<LiveSimConnectClient>();
    builder.Services.AddSingleton<ISimConnectClient>(s => s.GetRequiredService<LiveSimConnectClient>());
    builder.Services.AddHostedService(s => s.GetRequiredService<LiveSimConnectClient>());
}

var app = builder.Build();

app.MapMcp("/mcp");
app.MapMcp(RadioTools.Path);
app.MapRadio();
app.MapGet("/status", (ISimConnectClient sim) => sim.Status);
if (options.Voice.Enabled) app.MapVoice();
if (options.Mode == SimMode.Mock)
{
    app.MapPost("/mock/aircraft", (MockPatch patch, MockSimConnectClient mock) => mock.Patch(patch));
    app.MapPost("/mock/traffic", (List<TrafficAircraft> traffic, MockSimConnectClient mock) => mock.Traffic = traffic);
}

app.Logger.LogInformation("OpenATC ({Mode}) serving the radio at {Url} and MCP at {Url}/mcp", options.Mode, options.Url, options.Url);
app.Run();

public partial class Program;
