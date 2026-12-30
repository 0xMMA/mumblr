using System.Diagnostics;
using System.Runtime.InteropServices;
using Mumblr.App.Herdr;

namespace Mumblr.App.Tests;

/// <summary>
/// Against real windows, so on Windows only. There is no herdr on a build machine; a command prompt stands
/// in, which has its window the same way: from the console it runs on.
/// </summary>
public class HerdrWindowTests
{
    [Fact]
    public async Task The_window_a_console_program_runs_in_is_found_from_its_process()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

        // The app has no console. A test run may, and a process can only be on one.
        FreeConsole();

        var title = $"mumblr {Guid.NewGuid():N}";
        using var prompt = Process.Start(new ProcessStartInfo("cmd.exe", $"/k title {title}") { UseShellExecute = true })!;
        // herdr's server: the same kind of process, started by the same one, with no window to show.
        using var server = Process.Start(new ProcessStartInfo("cmd.exe", "/k") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true })!;
        try
        {
            var window = IntPtr.Zero;
            for (var i = 0; i < 100 && window == IntPtr.Zero; i++)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
                window = HerdrWindow.ConsoleWindowOf(prompt.Id);
            }

            window.ShouldNotBe(IntPtr.Zero);
            for (var i = 0; i < 100 && !TitleOf(window).Contains(title); i++)
                await Task.Delay(100, TestContext.Current.CancellationToken);
            TitleOf(window).ShouldContain(title, customMessage: "that window and no other");

            HerdrWindow.ConsoleWindowOf(server.Id).ShouldBe(IntPtr.Zero);
            HerdrWindow.Find([server.Id, prompt.Id]).ShouldBe(window, "where the server came from does not count");
            GetConsoleWindow().ShouldBe(IntPtr.Zero, "the console was only borrowed");
        }
        finally
        {
            prompt.Kill(entireProcessTree: true);
            server.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public void The_way_from_a_process_to_the_one_that_started_it_is_known()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        FreeConsole();

        using var hidden = Process.Start(new ProcessStartInfo("cmd.exe", "/k") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true })!;
        try
        {
            HerdrWindow.ParentOf(hidden.Id).ShouldBe(Environment.ProcessId);
            Should.NotThrow(() => HerdrWindow.Find([hidden.Id, int.MaxValue]), "one that has ended meanwhile");
        }
        finally
        {
            hidden.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public void Elsewhere_there_is_nothing_to_find()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "for the other systems");
        HerdrWindow.Activate(TestContext.Current.CancellationToken).ShouldBeFalse();
    }

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    private static string TitleOf(IntPtr window)
    {
        var text = new char[256];
        return new string(text, 0, GetWindowText(window, text, text.Length));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, [Out] char[] text, int length);
}
