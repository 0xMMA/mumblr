using System.Diagnostics;
using System.Text;
using Mumblr.Core.Config;

namespace Mumblr.Core.Commands;

/// <summary>Runs one stateless <c>claude -p</c> call against the dictation file.</summary>
public interface IClaudeCommandRunner
{
    /// <summary>
    /// A run that went wrong comes back as a failed result. Only a cancelled one throws, because
    /// that is not something to report.
    /// </summary>
    Task<CommandResult> RunAsync(string commandText, string absoluteFilePath, CancellationToken cancellationToken = default);
}

/// <summary>
/// Spawns the locally installed claude CLI. No multi-turn, no tool API of our own: Claude edits
/// the file with its native Read/Edit tools and reports back in one line.
/// </summary>
public sealed class ClaudeCommandRunner : IClaudeCommandRunner
{
    private readonly Func<ClaudeConfig> configFactory;

    /// <summary>No byte order mark: it would be the first character of the prompt.</summary>
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public ClaudeCommandRunner(Func<ClaudeConfig> configFactory) => this.configFactory = configFactory;

    public async Task<CommandResult> RunAsync(string commandText, string absoluteFilePath, CancellationToken cancellationToken = default)
    {
        var config = configFactory();
        var stopwatch = Stopwatch.StartNew();

        var startInfo = new ProcessStartInfo
        {
            FileName = config.Executable,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(absoluteFilePath))!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            // Said rather than inherited: without a console Windows would pick the code page, and
            // both directions carry umlauts.
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in ClaudeArgsBuilder.Build(config, absoluteFilePath))
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            return CommandResult.Failure($"Could not start '{config.Executable}': {ex.Message}", stopwatch.Elapsed);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        // Inside the call to Cancel, not after it: the next thing that happens to the file is the buffer
        // being written back, and a claude still finishing its edit would land on top. It is also the
        // only moment there is when the window is closing and nothing awaited comes back any more.
        using var stop = cancellationToken.Register(() => TryKill(process));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(config.TimeoutSeconds));

        try
        {
            await SendPromptAsync(process, ClaudeArgsBuilder.BuildPrompt(commandText, absoluteFilePath), timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            cancellationToken.ThrowIfCancellationRequested();
            return CommandResult.Failure($"Claude took longer than {config.TimeoutSeconds} s.", stopwatch.Elapsed);
        }

        // Killed, it exits like any other process, and that is not a failure to report.
        cancellationToken.ThrowIfCancellationRequested();

        var output = stdout.ToString();
        var error = stderr.ToString().Trim();

        if (process.ExitCode != 0)
            return CommandResult.Failure(
                $"Claude stopped with exit code {process.ExitCode}: {(error.Length > 0 ? error : output.Trim())}",
                stopwatch.Elapsed);

        if (ClaudeArgsBuilder.IsErrorResult(output))
            return new CommandResult(false, ClaudeArgsBuilder.ExtractSummary(output), output, stopwatch.Elapsed,
                ClaudeArgsBuilder.ExtractModel(output));

        var summary = ClaudeArgsBuilder.ExtractSummary(output);
        return new CommandResult(true, summary.Length > 0 ? summary : "(no summary)", output, stopwatch.Elapsed,
            ClaudeArgsBuilder.ExtractModel(output));
    }

    /// <summary>
    /// A claude that refuses a flag exits before it has read a word, and the write then fails on a
    /// closed pipe. The exit code and stderr say what happened; that failure must not hide them.
    /// </summary>
    private static async Task SendPromptAsync(Process process, string prompt, CancellationToken cancellationToken)
    {
        try
        {
            await process.StandardInput.WriteAsync(prompt.AsMemory(), cancellationToken).ConfigureAwait(false);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (process.HasExited)
                return;

            process.Kill(entireProcessTree: true);
            process.WaitForExit(milliseconds: 2000);
        }
        catch
        {
            // The process is already gone.
        }
    }
}
