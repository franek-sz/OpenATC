namespace OpenATC.Server.Radio;

/// <param name="Text">The pilot's words, or an [ATC_EVENT] when a controller should speak first.</param>
/// <param name="Context">The result of get_atc_context, taken for this turn.</param>
public sealed record BrainTurn(string Text, string Context)
{
    /// <summary>For brains that take one message. AGENTS.md explains the marker to the model.</summary>
    public string Message => $"{Text}\n\n[ATC_CONTEXT]\n{Context}";
}

/// <summary>Turns a pilot's call or an ATC event into what the controller says. Asked for one reply at a time.</summary>
public interface IAtcBrain
{
    /// <summary>Shown to the pilot, e.g. "Claude Code (haiku)".</summary>
    string Name { get; }

    /// <summary>Why it cannot answer as configured, in words for the pilot. Null when it can.</summary>
    string? Problem { get; }

    /// <summary>The model's final text as written. Empty when it had nothing to say.</summary>
    /// <exception cref="BrainException">It failed, with a message for the pilot.</exception>
    Task<string> ReplyAsync(BrainTurn turn, CancellationToken cancellationToken);

    /// <summary>Forgets the conversation, for a new flight.</summary>
    void Reset();
}

public sealed class BrainException(string message, Exception? inner = null) : Exception(message, inner);

public static class Brains
{
    /// <summary>The configured brain, or null when none is set up.</summary>
    public static IAtcBrain? Create(IServiceProvider services)
    {
        var options = services.GetRequiredService<OpenAtcOptions>();
        return options.Brain.Type switch
        {
            BrainKind.Api => Make<OpenAiCompatibleBrain>(),
            BrainKind.OpenCode => Make<OpenCodeBrain>(),
            BrainKind.Claude => Make<CliBrain>(new ClaudeCli(options.Brain.Claude)),
            BrainKind.Codex => Make<CliBrain>(new CodexCli(options.Brain.Codex)),
            BrainKind.Agy => Make<CliBrain>(new AgyCli(options.Brain.Agy)),
            _ => new[]
            {
                () => string.IsNullOrWhiteSpace(options.Brain.Api.Model) ? null : Make<OpenAiCompatibleBrain>(),
                () => Make<CliBrain>(new ClaudeCli(options.Brain.Claude)),
                () => Make<CliBrain>(new CodexCli(options.Brain.Codex)),
                () => CliPrograms.Find("opencode") is null ? null : Make<OpenCodeBrain>(),
                () => Make<CliBrain>(new AgyCli(options.Brain.Agy)),
            }.Select(make => make()).FirstOrDefault(brain => brain is { Problem: null }),
        };

        IAtcBrain Make<T>(params object[] arguments) where T : IAtcBrain => ActivatorUtilities.CreateInstance<T>(services, arguments);
    }
}
