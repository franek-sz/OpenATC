using OpenATC.Server;
using OpenATC.Server.Services;
using OpenATC.Server.SimConnect;
using OpenATC.Server.Tools;

// appsettings.json sits next to the executable, whatever folder the service is started from.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

if (FindConfigFile() is { } configFile) builder.Configuration.AddJsonFile(configFile, optional: false);
// Environment and command line stay stronger than the config file.
builder.Configuration.AddEnvironmentVariables().AddCommandLine(args);

var options = builder.Configuration.GetSection(OpenAtcOptions.Section).Get<OpenAtcOptions>() ?? new OpenAtcOptions();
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
builder.Services.AddMcpServer().WithHttpTransport().WithTools<AtcTools>().WithTools<LookupTools>();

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
app.MapGet("/status", (ISimConnectClient sim) => sim.Status);
if (options.Mode == SimMode.Mock)
{
    app.MapPost("/mock/aircraft", (MockPatch patch, MockSimConnectClient mock) => mock.Patch(patch));
    app.MapPost("/mock/traffic", (List<TrafficAircraft> traffic, MockSimConnectClient mock) => mock.Traffic = traffic);
}

app.Logger.LogInformation("OpenATC ({Mode}) serving MCP at {Url}/mcp", options.Mode, options.Url);
app.Run();

static string? FindConfigFile()
{
    foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "config", "openatc.json");
            if (File.Exists(candidate)) return candidate;
        }
    return null;
}

public partial class Program;
