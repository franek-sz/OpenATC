using System.Text.Json;
using OpenATC.Server.Services;

namespace OpenATC.Server.Voice;

/// <summary>Finds finished ATC replies in OpenCode's event stream.</summary>
/// <param name="currentSpeaker">Asked when a reply starts: by its end the pilot may have read it and retuned.</param>
public sealed class ReplyReader(Func<Speaker> currentSpeaker)
{
    private sealed class Reply
    {
        public required Speaker Speaker { get; set; }
        public string Text { get; set; } = "";
        public string Earlier { get; set; } = "";
    }

    private readonly Dictionary<string, Reply> _replies = [];

    public (string Text, Speaker Speaker)? Read(string eventJson)
    {
        using var json = JsonDocument.Parse(eventJson);
        if (!json.RootElement.TryGetProperty("type", out var type) || !json.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object || Text(data, "sessionID") is not { } session) return null;

        switch (type.GetString())
        {
            case "session.step.started":
                if (Text(data, "agent") != "atc") _replies.Remove(session);
                else if (_replies.TryGetValue(session, out var going)) (going.Speaker, going.Text) = (currentSpeaker(), "");
                else _replies[session] = new() { Speaker = currentSpeaker() };
                return null;

            case "session.text.ended" when _replies.TryGetValue(session, out var reply):
                reply.Text = $"{reply.Text} {Text(data, "text")}".Trim();
                return null;

            case "session.step.ended" when _replies.TryGetValue(session, out var reply):
                if (Text(data, "finish") == "tool-calls")
                {
                    // Usually "let me check", but some models write the transmission next to their last tool call.
                    if (reply.Text.Length > 0) reply.Earlier = reply.Text;
                    return null;
                }
                _replies.Remove(session);
                var final = reply.Text.Length > 0 ? reply.Text : reply.Earlier;
                return final.Length > 0 ? (final, reply.Speaker) : null;

            case "session.step.failed" or "session.execution.failed" or "session.execution.interrupted" or "session.execution.succeeded":
                _replies.Remove(session);
                return null;

            default:
                return null;
        }
    }

    private static string? Text(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>Speaks every ATC reply in the pilot's chat. It only listens, so the model spends nothing on it.</summary>
public sealed class OpenCodeListener(OpenCodeClient openCode, RadioVoice voice, ILogger<OpenCodeListener> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connectedBefore = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var replies = new ReplyReader(voice.CurrentSpeaker);
                await foreach (var message in openCode.EventsAsync(stoppingToken))
                {
                    if (!connectedBefore) logger.LogInformation("ATC voice is listening to the chat");
                    connectedBefore = true;
                    if (replies.Read(message) is var (text, speaker)) voice.Transmit(text, speaker);
                }
            }
            catch (Exception e) when (e is HttpRequestException or IOException or JsonException or TimeoutException
                or OperationCanceledException && !stoppingToken.IsCancellationRequested)
            {
                // The launcher starts OpenCode after this service, so failing at first is normal.
                if (connectedBefore) logger.LogWarning("Lost the chat's event stream, reconnecting: {Message}", e.Message);
            }
            await Task.Delay(RetryDelay, stoppingToken);
        }
    }
}
