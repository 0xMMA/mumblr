using System.Text;
using Mumblr.Core.Commands;
using Mumblr.Core.Config;

namespace Mumblr.Core.Tests;

/// <summary>
/// The process around <c>claude</c>, against a script that stands in for it. Linux only: what is
/// tested is the pipe, and a .cmd stand-in would add cmd.exe's own code page to the question.
/// </summary>
public sealed class ClaudeCommandRunnerTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("mumblr-runner-").FullName;

    private string File_ => Path.Combine(directory, "dictated.md");

    private ClaudeCommandRunner Runner(string script, int timeoutSeconds = 20)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in is a shell script.");

        var path = Path.Combine(directory, "claude");
        File.WriteAllText(path, "#!/bin/sh\n" + script);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        return new ClaudeCommandRunner(() => new ClaudeConfig { Executable = path, TimeoutSeconds = timeoutSeconds });
    }

    [Fact]
    public async Task The_whole_prompt_arrives_on_stdin_umlauts_and_all()
    {
        // Longer than any pipe buffer and than the command line Windows allows.
        var command = "Kürze das größte Stück. " + new string('ä', 100_000);
        var runner = Runner("cat > \"$(dirname \"$0\")/prompt\"\necho '{\"result\":\"fertig, schön\"}'");

        var result = await runner.RunAsync(command, File_, TestContext.Current.CancellationToken);

        result.Success.ShouldBeTrue(result.Summary);
        result.Summary.ShouldBe("fertig, schön");

        var bytes = await File.ReadAllBytesAsync(Path.Combine(directory, "prompt"), TestContext.Current.CancellationToken);
        bytes[0].ShouldBe((byte)'F', "a byte order mark would be the first thing Claude reads");
        Encoding.UTF8.GetString(bytes).ShouldBe(ClaudeArgsBuilder.BuildPrompt(command, File_));
    }

    [Fact]
    public async Task A_claude_that_quits_without_reading_is_reported_in_its_own_words()
    {
        var runner = Runner("echo 'error: unknown option --effort' >&2\nexit 1");

        var result = await runner.RunAsync(new string('x', 500_000), File_, TestContext.Current.CancellationToken);

        result.Success.ShouldBeFalse();
        result.Summary.ShouldContain("unknown option --effort");
    }

    [Fact]
    public async Task A_claude_that_never_reads_runs_into_the_timeout()
    {
        var runner = Runner("sleep 30", timeoutSeconds: 1);

        var result = await runner.RunAsync(new string('x', 500_000), File_, TestContext.Current.CancellationToken);

        result.Success.ShouldBeFalse();
        result.Summary.ShouldContain("longer than 1 s");
    }

    [Fact]
    public async Task Calling_it_off_ends_the_process_before_it_says_so()
    {
        // Still writing after the caller moved on would put half an edit over the restored text.
        var late = Path.Combine(directory, "late");
        var runner = Runner($"sleep 1; touch '{late}'", timeoutSeconds: 30);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Should.ThrowAsync<OperationCanceledException>(() => runner.RunAsync("x", File_, cancellation.Token));

        await Task.Delay(1500, TestContext.Current.CancellationToken);
        File.Exists(late).ShouldBeFalse();
    }

    [Fact]
    public async Task The_process_is_gone_when_the_cancel_returns()
    {
        // A window that is closing has no later: it cancels, writes the text back and ends.
        var pid = Path.Combine(directory, "pid");
        var runner = Runner($"echo $$ > '{pid}.tmp'; mv '{pid}.tmp' '{pid}'; sleep 30");
        using var cancellation = new CancellationTokenSource();

        var running = runner.RunAsync("x", File_, cancellation.Token);
        while (!File.Exists(pid))
            await Task.Delay(20, TestContext.Current.CancellationToken);

        cancellation.Cancel();

        Should.Throw<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(int.Parse(File.ReadAllText(pid))));
        await Should.ThrowAsync<OperationCanceledException>(() => running);
    }

    public void Dispose() => TestDirectories.Delete(directory);
}
