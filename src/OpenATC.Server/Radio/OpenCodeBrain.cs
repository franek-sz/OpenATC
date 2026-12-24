using System.Text.Json;
using OpenATC.Server.Services;
using OpenATC.Server.Voice;

namespace OpenATC.Server.Radio;

/// <summary>Uses a local `opencode serve`, and with it whatever subscription OpenCode is signed in to.</summary>
public sealed class OpenCodeBrain(OpenCodeClient openCode, OpenAtcOptions options) : IAtcBrain
{
    private static readonly Speaker Nobody = new(RadioStatus.OK, ControllerRole.Unknown, null, PhraseologyStyle.ICAO, null);

    private string? _session;

    public string Name => options.Brain.OpenCode.Model is { Length: > 0 } model ? $"OpenCode ({model})" : "OpenCode";

    public string? Problem => openCode.Enabled ? null : "OpenCode is not connected. Start OpenATC with start-radio.bat.";

    public void Reset() => _session = null;

    public async Task<string> ReplyAsync(BrainTurn turn, CancellationToken cancellationToken)
    {
        try
        {
            // Listening has to start before the question is asked, or a quick answer could be missed.
            await using var events = openCode.EventsAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
            if (!await events.MoveNextAsync()) throw new BrainException("OpenCode closed the connection.");
            _session ??= await openCode.CreateSessionAsync("OpenATC Radio", options.Brain.OpenCode.Model, cancellationToken);
            await openCode.PromptAsync(_session, turn.Message, cancellationToken);
            try
            {
                return await ReadReplyAsync(events, _session);
            }
            catch (OperationCanceledException)
            {
                // Otherwise it would go on working on an answer nobody is waiting for.
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await openCode.InterruptAsync(_session, limit.Token);
                throw;
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or TimeoutException)
        {
            _session = null;
            throw new BrainException($"OpenCode could not be reached: {e.Message}", e);
        }
    }

    private static async Task<string> ReadReplyAsync(IAsyncEnumerator<string> events, string session)
    {
        var reader = new ReplyReader(() => Nobody);
        var reply = "";
        while (await events.MoveNextAsync())
        {
            using var json = JsonDocument.Parse(events.Current);
            if (!json.RootElement.TryGetProperty("type", out var type) || !json.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("sessionID", out var id) || id.GetString() != session) continue;
            if (reader.Read(events.Current) is var (text, _)) reply = text;
            switch (type.GetString())
            {
                case "session.execution.succeeded":
                    return reply;
                case "session.execution.interrupted":
                    throw new BrainException("OpenCode was interrupted.");
                case "session.execution.failed":
                    throw new BrainException("OpenCode failed: " + (data.TryGetProperty("error", out var error)
                        && error.TryGetProperty("message", out var message) ? message.ToString() : "no reason given"));
            }
        }
        throw new BrainException("OpenCode closed the connection before it answered.");
    }
}
