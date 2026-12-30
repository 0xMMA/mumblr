using System.Diagnostics;
using System.Text;

namespace Mumblr.Core.Herdr;

/// <summary>The herdr executable on this computer.</summary>
internal static class HerdrProcess
{
    /// <summary>A machine is asked over SSH, and Windows builds that connection anew every time.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The file itself, not whatever a shell would make of the name: on Windows that could be a .cmd, and
    /// cmd.exe reads a dictation for percent signs and quotes.
    /// </summary>
    public static string? Find()
    {
        var name = OperatingSystem.IsWindows() ? "herdr.exe" : "herdr";
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();

        // Where its installer puts it. A PATH that was changed does not reach what is already running.
        if (OperatingSystem.IsWindows())
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Herdr", "bin"));

        return FindIn(folders, name);
    }

    /// <summary>
    /// Whole paths only. A "." in PATH means the folder mumblr was started in, which can be a repository
    /// somebody cloned, with a herdr of its own.
    /// </summary>
    internal static string? FindIn(IEnumerable<string> folders, string name) =>
        folders.Select(folder => folder.Trim('"')).Where(Path.IsPathFullyQualified).Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);

    public static Task<HerdrOutput> CallAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        // Away from the caller's thread, which is the window's: the search and the start both touch the disk.
        Task.Run(() => RunAsync(Find() ?? throw new FileNotFoundException("it is no longer installed."), arguments, cancellationToken), cancellationToken);

    internal static async Task<HerdrOutput> RunAsync(string file, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo
        {
            FileName = file,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Patience);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("no process.");
        // Nothing to type a password into, so nothing waits for one.
        process.StandardInput.Close();

        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return new(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
                // Gone on its own in the meantime.
            }

            throw;
        }
    }
}
