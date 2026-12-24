using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace OpenATC.Server.Radio;

/// <summary>
/// Uses a command line AI the pilot already pays for. Every reply is one run of the program that continues the same
/// conversation, with the ATC tools attached and everything else switched off.
/// </summary>
public sealed class CliBrain(ICliProgram program, OpenAtcOptions options, AtcPrompts prompts, ILogger<CliBrain> logger) : IAtcBrain
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string? _path = CliPrograms.Find(program.Options.Command is { Length: > 0 } command ? command : program.Command);
    private string? _session;

    public string Name => program.Options.Model is { Length: > 0 } model ? $"{program.Name} ({model})" : program.Name;

    public string? Problem => _path is not null ? null
        : $"{program.Name} was not found. Install it and sign in, or set Brain:{program.ConfigKey}:Command in config/openatc.json.";

    /// <summary>Away from any project, so that nobody's coding instructions reach the controller.</summary>
    internal static string WorkingFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenATC", "radio");

    public void Reset() => _session = null;

    public async Task<string> ReplyAsync(BrainTurn turn, CancellationToken cancellationToken)
    {
        if (_path is null) throw new BrainException(Problem!);
        try
        {
            Directory.CreateDirectory(WorkingFolder);
            var setup = program.Prepare(WorkingFolder, prompts.Build(), options.Url.TrimEnd('/') + RadioTools.Path);
            var (exitCode, output, errors) = await RunAsync(setup, turn.Message, cancellationToken);
            var answer = program.Read(output);
            if (answer.Error is null && exitCode == 0)
            {
                _session = answer.Session ?? _session;
                return answer.Text;
            }

            logger.LogWarning("{Program} ended with code {Code}: {Output} {Errors}", program.Name, exitCode, output, errors);
            // The conversation may be what is broken, and the next call carries all that matters anyway.
            _session = null;
            throw new BrainException($"{program.Name} failed: {FirstLine(answer.Error) ?? FirstLine(errors) ?? $"exit code {exitCode}"}");
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new BrainException($"{program.Name} could not be run: {e.Message}", e);
        }
    }

    private async Task<(int ExitCode, string Output, string Errors)> RunAsync(CliSetup setup, string message, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(_path!)
        {
            WorkingDirectory = WorkingFolder,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };
        foreach (var argument in program.Arguments(setup, _session, message)) start.ArgumentList.Add(argument);
        foreach (var (name, value) in setup.Environment) start.Environment[name] = value;

        using var process = Process.Start(start) ?? throw new BrainException($"{program.Name} did not start.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            if (program.UsesStdin) await process.StandardInput.WriteAsync(message.AsMemory(), cancellationToken);
            process.StandardInput.Close();
            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await output, await errors);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    private static string? FirstLine(string? text) =>
        text?.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is { } line
            ? line.Length > 300 ? line[..300] + "..." : line : null;
}
