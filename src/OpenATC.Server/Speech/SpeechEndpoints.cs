namespace OpenATC.Server.Speech;

/// <summary>Talking to ATC from the Radio Web UI, and its Mic &amp; PTT settings.</summary>
public static class SpeechEndpoints
{
    private static readonly TimeSpan BindingPatience = TimeSpan.FromSeconds(10);

    /// <param name="radio">The /radio group, which refuses requests from other web sites.</param>
    public static void MapSpeech(this RouteGroupBuilder radio)
    {
        radio.MapGet("/stt", (OpenAtcOptions options, ISpeechRecognizer recognizer, IMicrophone microphone, IButtonWatcher buttons, PushToTalk ptt) => new
        {
            options.Stt.Enabled,
            // Null when the speech stays on this computer.
            SentTo = options.Stt.Provider == SttProvider.Api && !options.Stt.Api.IsLocal && Uri.TryCreate(options.Stt.Api.BaseUrl, UriKind.Absolute, out var address)
                ? address.Host : null,
            recognizer.Models,
            options.Stt.Model,
            ptt.Problem,
            Microphones = microphone.Devices,
            options.Stt.InputDevice,
            options.Stt.KeepMicWarm,
            buttons.Controllers,
            Ptt = options.Stt.Ptt.Label,
            options.Stt.AutoTransmit,
        });
        radio.MapPost("/stt", (SpeechChange change, PushToTalk ptt) => Saved(ptt.Change(change)));
        radio.MapPost("/stt/test", (PushToTalk ptt, CancellationToken cancellationToken) => ptt.TestAsync(cancellationToken));
        radio.MapPost("/ptt/start", (PushToTalk ptt) => ptt.Start() is { } problem ? Results.BadRequest(problem) : Results.NoContent());
        radio.MapPost("/ptt/stop", (PushToTalk ptt) =>
        {
            ptt.Stop();
            return Results.NoContent();
        });
        radio.MapPost("/ptt/bind", async (PushToTalk ptt, OpenAtcOptions options, CancellationToken cancellationToken) =>
        {
            var (bound, problem) = await ptt.ChooseButtonAsync(BindingPatience, cancellationToken);
            return new { Bound = bound, Ptt = options.Stt.Ptt.Label, Problem = problem };
        });
        radio.MapPost("/ptt/unbind", (PushToTalk ptt) => Saved(ptt.Bind(new())));
    }

    private static IResult Saved(string? problem) => problem is null ? Results.NoContent() : Results.BadRequest(problem);
}
