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

        using var prompt = Process.Start(new ProcessStartInfo("cmd.exe", "/k") { UseShellExecute = true })!;
        try
        {
            var window = IntPtr.Zero;
            for (var i = 0; i < 100 && window == IntPtr.Zero; i++)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
                window = HerdrWindow.Find([prompt.Id]);
            }

            window.ShouldNotBe(IntPtr.Zero);
            IsWindowVisible(window).ShouldBeTrue();
            GetConsoleWindow().ShouldBe(IntPtr.Zero, "the console was only borrowed");
        }
        finally
        {
            prompt.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public void One_without_a_window_is_passed_over_and_its_parent_is_known()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        FreeConsole();

        using var hidden = Process.Start(new ProcessStartInfo("cmd.exe", "/k") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true })!;
        try
        {
            HerdrWindow.ParentOf(hidden.Id).ShouldBe(Environment.ProcessId);
            Should.NotThrow(() => HerdrWindow.Find([hidden.Id, int.MaxValue]));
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
        HerdrWindow.Activate().ShouldBeFalse();
    }

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);
}
