using System;
using System.IO;
using Avalonia;
using Mumblr.App.Updates;
using Mumblr.App.ViewModels;
using Mumblr.App.Views;
using Mumblr.Core.CommandLine;
using Mumblr.Core.Config;
using Velopack;

namespace Mumblr.App;

internal static class Program
{
    /// <summary>The folder the dictation file is written to. Set from the command line before the UI starts.</summary>
    public static string TargetDirectory { get; private set; } = Directory.GetCurrentDirectory();

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        // Typed in a terminal. None of Velopack's hooks comes this way.
        if (ConsoleEntry.IsThis)
            return RunCommand(args) ?? ConsoleEntry.OpenWindow(args);

        // Velopack has to run first: it handles install/update/uninstall hooks and exits for them.
        // mumblr is a command you type in a repo folder, so installing it has to put it on PATH -
        // Velopack does not, and without it `mumblr .` is not a thing you can run.
        VelopackApp.Build()
            .OnAfterInstallFastCallback(_ => PathRegistration.Register())
            .OnAfterUpdateFastCallback(_ => PathRegistration.Register())
            .OnBeforeUninstallFastCallback(_ => PathRegistration.Unregister())
            // On by default, it installs whatever was downloaded last, without asking - also a
            // pre-release somebody has switched away from since.
            .SetAutoApplyOnStartup(false)
            .Run();

        // Past the console entry: a terminal from before the update, or the program itself called by its path.
        if (RunCommand(args) is { } answer)
            return answer;

        TargetDirectory = ResolveTargetDirectory(args);

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Null when a window is to open.</summary>
    private static int? RunCommand(string[] args) =>
        MumblrCommand.Run(args, ConfigStore.Default(), MainViewModel.RunningVersion, ConsoleEntry.Output, ConsoleEntry.Error);

    /// <summary>`mumblr .` means "write the dictation file here". No argument means the current directory.</summary>
    internal static string ResolveTargetDirectory(string[] args) =>
        ResolveTargetDirectory(args, Directory.GetCurrentDirectory(), AppContext.BaseDirectory);

    internal static string ResolveTargetDirectory(string[] args, string currentDirectory, string applicationDirectory)
    {
        // Only the first argument is the target folder. Anything that starts with a dash belongs to
        // a switch, and its value must not be mistaken for a path.
        var candidate = args.Length > 0 && !args[0].StartsWith('-') ? args[0] : null;

        string target;
        if (string.IsNullOrWhiteSpace(candidate))
        {
            target = currentDirectory;
        }
        else
        {
            try
            {
                target = Path.GetFullPath(candidate);
            }
            catch (Exception)
            {
                target = currentDirectory;
            }
        }

        return IsInsideApplicationDirectory(target, applicationDirectory) ? FallbackDirectory() : target;
    }

    /// <summary>
    /// Launched from the start menu shortcut, the working directory is the install folder itself -
    /// and for a Velopack install that is `current`, which the next update replaces wholesale. A
    /// dictation written there is deleted by the first update that lands. Nothing about the app is
    /// meant to live inside its own program folder, so anywhere else is safer than there.
    /// </summary>
    internal static bool IsInsideApplicationDirectory(string target, string applicationDirectory)
    {
        if (string.IsNullOrWhiteSpace(applicationDirectory))
            return false;

        try
        {
            var app = Path.TrimEndingDirectorySeparator(Path.GetFullPath(applicationDirectory));
            var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));

            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            return candidate.Equals(app, comparison)
                   || candidate.StartsWith(app + Path.DirectorySeparatorChar, comparison);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Resolving a path creates nothing: DictationDocument.Create makes the directory when it
    /// writes, and a resolve that touched the filesystem meant `dotnet test` left a folder in the
    /// user's home - and that an access error crashed before there was a window to report it in.
    /// </summary>
    private static string FallbackDirectory()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        return string.IsNullOrWhiteSpace(documents)
            ? Path.Combine(Path.GetTempPath(), "mumblr")
            : Path.Combine(documents, "mumblr");
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithMumblrFonts()
            .LogToTrace();
}
