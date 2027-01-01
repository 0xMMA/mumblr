using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Mumblr.App;

/// <summary>
/// `mumblr` as it is typed in a terminal: <c>bin\mumblr.exe</c>, the same program behind an entry that belongs to the
/// console. The one that opens the window belongs to the desktop. No shell waits for that, it has nothing to write
/// to, and Velopack's stub in front of it passes on neither what it says nor how it ended.
/// </summary>
internal static partial class ConsoleEntry
{
    /// <summary>Where it is, seen from the program. See the target PublishConsoleEntry.</summary>
    public const string Folder = "bin";

    public static bool IsThis => IsConsoleEntry(Environment.ProcessPath, AppContext.BaseDirectory);

    internal static bool IsConsoleEntry(string? processPath, string applicationDirectory) =>
        Path.GetDirectoryName(processPath) is { } folder
        && Path.GetFullPath(folder).Equals(
            Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(applicationDirectory)), Folder),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Starts the one with the window and does not wait for it, so the terminal is free again at once.</summary>
    public static int OpenWindow(IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, Path.GetFileName(Environment.ProcessPath!)))
        {
            // Through the shell it inherits nothing. With the pipes of this one, whoever reads from them would wait
            // until the window is closed.
            UseShellExecute = OperatingSystem.IsWindows(),
            WorkingDirectory = Directory.GetCurrentDirectory(),
        };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);

        using var window = Process.Start(start);

        // The user has just pressed Enter in here, so this one may pass the foreground on.
        if (window is not null && OperatingSystem.IsWindows())
            AllowSetForegroundWindow(window.Id);
        return 0;
    }

    /// <summary>
    /// UTF-8 to everybody who reads along, as git and the others do it. A console gets what it is set to: in another
    /// character set it would show two odd letters for an umlaut.
    /// </summary>
    public static TextWriter Output => Console.IsOutputRedirected ? Utf8(Console.OpenStandardOutput()) : Console.Out;

    public static TextWriter Error => Console.IsErrorRedirected ? Utf8(Console.OpenStandardError()) : Console.Error;

    private static StreamWriter Utf8(Stream stream) => new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
