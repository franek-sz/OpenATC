namespace OpenATC.Server.Voice;

/// <summary>
/// Replies that a chat client other than OpenCode passes on to be spoken. They can come with a state update or on their own,
/// and some models do both for the same reply, so a repeat is only spoken when the pilot has called again in between.
/// </summary>
public sealed class HandedOverReplies(RadioVoice voice, TimeProvider time)
{
    /// <summary>In case a model answers the pilot's next call without looking at the context first.</summary>
    private static readonly TimeSpan ForgetAfter = TimeSpan.FromSeconds(60);

    private readonly Lock _lock = new();
    private string? _last;
    private DateTimeOffset _spokenAt;

    /// <returns>False when there is nothing to hear.</returns>
    public bool Speak(string text)
    {
        var words = new string([.. text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
        lock (_lock)
        {
            if (words == _last && time.GetUtcNow() - _spokenAt < ForgetAfter) return true;
            if (!voice.Transmit(text, voice.CurrentSpeaker())) return false;
            (_last, _spokenAt) = (words, time.GetUtcNow());
            return true;
        }
    }

    /// <summary>The pilot said something new, so the same answer may be due again.</summary>
    public void PilotCalled()
    {
        lock (_lock) _last = null;
    }
}
