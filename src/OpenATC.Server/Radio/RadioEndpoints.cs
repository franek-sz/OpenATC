using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenATC.Server.Services;
using OpenATC.Server.Speech;
using OpenATC.Server.Voice;

namespace OpenATC.Server.Radio;

public sealed record PilotCall(string? Text);
public sealed record SimBriefRequest(string? Username);
public sealed record VoiceChange(bool? Muted, double? Volume);

/// <summary>The Radio Web UI at / and what it talks to under /radio.</summary>
public static class RadioEndpoints
{
    private const int LongestCall = 1000;
    private static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static void MapRadio(this WebApplication app)
    {
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = file =>
            {
                file.Context.Response.Headers.CacheControl = "no-cache";
                file.Context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'";
            },
        });

        var radio = app.MapGroup("/radio").AddEndpointFilter(RefuseOtherSites);
        radio.MapGet("/state", (RadioReport report) => Results.Json(report.Create(), Json));
        radio.MapGet("/stream", StreamAsync);
        radio.MapPost("/transmit", (PilotCall call, RadioSession session) =>
            string.IsNullOrWhiteSpace(call.Text) ? Results.BadRequest("Say something first.")
            : call.Text.Length > LongestCall ? Results.BadRequest($"A call can have at most {LongestCall} characters.")
            : Results.Json(session.Transmit(call.Text.Trim()), Json, statusCode: StatusCodes.Status202Accepted));
        radio.MapPost("/reset", async (RadioSession session) =>
        {
            await session.StartNewFlightAsync();
            return Results.NoContent();
        });
        radio.MapPost("/simbrief", LoadSimBriefAsync);
        radio.MapPost("/voice", (VoiceChange change, OpenAtcOptions options, IServiceProvider services) =>
        {
            if (services.GetService<RadioVoice>() is not { } voice) return Results.BadRequest("Voice is turned off in config/openatc.json.");
            if (change.Volume is { } volume) options.Voice.Volume = Math.Clamp(volume, 0, 1);
            if (change.Muted is { } muted) voice.Muted = muted;
            return Results.NoContent();
        });
        radio.MapPost("/voice/test", (IServiceProvider services) =>
        {
            if (services.GetService<RadioVoice>() is not { } voice) return Results.BadRequest("Voice is turned off in config/openatc.json.");
            // Works without a flight too: this is for setting up the headset.
            var speaker = voice.CurrentSpeaker() with { Status = RadioStatus.OK };
            return voice.Transmit("Radio check, readability five, QNH 1013, contact Tower 118.300", speaker)
                ? Results.NoContent() : Results.BadRequest("The voice is muted.");
        });
        radio.MapSpeech();
    }

    /// <summary>
    /// Any web page the pilot has open could send requests to this address, and a browser says so in the Origin header.
    /// </summary>
    private static async ValueTask<object?> RefuseOtherSites(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        var origin = request.Headers.Origin.ToString();
        var own = origin.Length == 0 || Uri.TryCreate(origin, UriKind.Absolute, out var from)
            && string.Equals(from.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase);
        return own ? await next(context) : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    private static async Task<IResult> LoadSimBriefAsync(
        SimBriefRequest request, OpenAtcOptions options, SimBriefClient simBrief, AtcStateMachine atc, RadioSession session, CancellationToken cancellationToken)
    {
        var name = string.IsNullOrWhiteSpace(request.Username) ? options.SimBriefUsername : request.Username.Trim();
        if (string.IsNullOrWhiteSpace(name)) return Results.Json(new { NeedsUsername = true }, Json, statusCode: StatusCodes.Status400BadRequest);
        var (plan, error) = await simBrief.FetchAsync(name, cancellationToken);
        if (plan is null) return Results.BadRequest(error);
        atc.LoadPlan(plan);
        session.Notify($"Flight plan loaded: {plan.Callsign} {plan.Origin} to {plan.Destination}".Replace("  ", " "));
        return Results.NoContent();
    }

    /// <summary>
    /// "transcript" replaces all lines, "entry" adds one, and "state" comes every second and whenever ATC starts or stops thinking.
    /// While the pilot talks, "microphone" tells how loud. "draft" is for the call box and "hint" for a moment only.
    /// </summary>
    private static async Task StreamAsync(HttpContext http, RadioSession session, RadioReport report, IHostApplicationLifetime lifetime)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        using var subscription = session.Subscribe();
        await using var timer = new Timer(_ => subscription.Tick(), null, TimeSpan.Zero, StatusInterval);
        try
        {
            await foreach (var change in subscription.Changes.ReadAllAsync(stop.Token))
            {
                await SendAsync(change.Event, change.Data
                    ?? (ReferenceEquals(change, RadioChange.Transcript) ? session.Transcript : report.Create()));
            }
        }
        catch (OperationCanceledException)
        {
            // The page was closed, or the service is stopping.
        }

        async Task SendAsync(string name, object data)
        {
            await http.Response.WriteAsync($"event: {name}\ndata: {JsonSerializer.Serialize(data, Json)}\n\n", Encoding.UTF8, stop.Token);
            await http.Response.Body.FlushAsync(stop.Token);
        }
    }
}
