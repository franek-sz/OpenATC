using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using OpenATC.Server.Voice;

namespace OpenATC.Server.Speech;

/// <summary>Sends the speech to any service with an OpenAI-compatible transcription API, on the internet or on this computer.</summary>
public sealed class ApiRecognizer(IHttpClientFactory http, OpenAtcOptions options, ILogger<ApiRecognizer> logger) : ISpeechRecognizer
{
    /// <summary>Whisper reads no more of the hint than about this.</summary>
    private const int LongestHint = 800;

    private Uri? Address => Uri.TryCreate($"{options.Stt.Api.BaseUrl.TrimEnd('/')}/audio/transcriptions", UriKind.Absolute, out var address) ? address : null;

    public IReadOnlyList<string> Models => [];

    public string? Problem =>
        string.IsNullOrWhiteSpace(options.Stt.Api.Model) ? "No model is set for speech recognition. Set Stt:Api:Model in config/openatc.json."
        : Address is null ? "Stt:Api:BaseUrl in config/openatc.json is not a web address."
        : options.Stt.Api.Key is null && !options.Stt.Api.IsLocal ? "No API key is set for speech recognition. Set Stt:Api:ApiKey or ApiKeyVariable in config/openatc.json."
        : null;

    public void Prepare() { }

    public async Task<string?> TranscribeAsync(AudioClip speech, SpeechHints hints, CancellationToken cancellationToken)
    {
        if (Problem is { } problem) throw new SpeechException(problem);
        var api = options.Stt.Api;
        var started = Stopwatch.GetTimestamp();
        var sound = new ByteArrayContent(speech.ToWav());
        sound.Headers.ContentType = new("audio/wav");
        sound.Headers.ContentDisposition = new("form-data") { Name = "\"file\"", FileName = "\"call.wav\"" };
        var form = new MultipartFormDataContent { sound };
        Add("model", api.Model!);
        Add("language", "en");
        Add("response_format", "json");
        Add("temperature", "0");
        Add("prompt", hints.Description.Length <= LongestHint ? hints.Description : hints.Description[..LongestHint]);
        using var request = new HttpRequestMessage(HttpMethod.Post, Address) { Content = form };
        if (api.Key is { } key) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var response = await http.CreateClient(nameof(ApiRecognizer)).SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Speech recognition by {Host} failed with {Status}: {Body}", Address!.Host, (int)response.StatusCode, body.Length > 500 ? body[..500] : body);
                throw new SpeechException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The speech recognition service refused the API key.",
                    HttpStatusCode.TooManyRequests => "The speech recognition service is busy, or your limit there is used up.",
                    _ => $"The speech recognition service answered with an error ({(int)response.StatusCode}). The details are in the log.",
                });
            }
            using var json = JsonDocument.Parse(body);
            var text = Transcript.Clean(json.RootElement.GetProperty("text").GetString());
            logger.LogInformation("Understood {Length:0.0} s of speech after {Delay} ms: {Text}", speech.Duration.TotalSeconds,
                (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds, text ?? "nothing");
            return text;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException
            || e is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new SpeechException($"The speech recognition service at {Address!.Host} did not answer.", e);
        }

        // In quotes, which .NET leaves out and some services insist on.
        void Add(string name, string value) => form.Add(new StringContent(value), $"\"{name}\"");
    }
}
