using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Mumblr.App.Updates;

/// <summary>
/// Puts the installed mumblr on the user's PATH, and takes it off again on uninstall.
///
/// The whole product is a command you type in a repo folder - `mumblr .` - and neither the
/// installer nor an unzipped portable build gave you that command. Velopack does not touch PATH,
/// so the app has to.
/// </summary>
internal static partial class PathRegistration
{
    /// <summary>
    /// The folder of <see cref="ConsoleEntry"/>, and the one of Velopack's stub above it, which was the entry up to
    /// 0.5.1. Null where nothing is installed: an unzipped portable build has the stub as well, but no hook ever
    /// runs there.
    ///
    /// The entry goes into <c>current</c>, which every update replaces. It is a name and not a folder that is held
    /// open, and the one after the update has the same.
    /// </summary>
    public static (string Command, string Stub)? Resolve(string applicationDirectory, Func<string, bool> fileExists)
    {
        var application = Path.TrimEndingDirectorySeparator(applicationDirectory);
        var stub = Path.GetDirectoryName(application);
        var command = Path.Combine(application, ConsoleEntry.Folder);

        return !string.IsNullOrEmpty(stub) && fileExists(Path.Combine(stub, "mumblr.exe")) && fileExists(Path.Combine(command, "mumblr.exe"))
            ? (command, stub)
            : null;
    }

    /// <summary>
    /// Adds the directory once, in the place of the old one if that is there: the first mumblr on the PATH is the one
    /// that answers. Returns the new value, or null when nothing changed.
    /// </summary>
    public static string? WithEntry(string? path, string directory, string old)
    {
        var entries = Split(path);
        var ours = entries.Where(entry => Matches(entry, directory) || Matches(entry, old)).ToList();
        if (ours.Count == 1 && Matches(ours[0], directory))
            return null;

        var place = ours.Count == 0 ? entries.Count : entries.IndexOf(ours[0]);
        entries.RemoveAll(ours.Contains);
        entries.Insert(place, directory);
        return string.Join(';', entries);
    }

    /// <summary>Removes every occurrence. Returns the new value, or null when nothing changed.</summary>
    public static string? WithoutEntry(string? path, string directory, string old)
    {
        var entries = Split(path);
        var kept = entries.Where(entry => !Matches(entry, directory) && !Matches(entry, old)).ToList();

        return kept.Count == entries.Count ? null : string.Join(';', kept);
    }

    private static System.Collections.Generic.List<string> Split(string? path) =>
        (path ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

    /// <summary>
    /// Windows paths are case insensitive, and a trailing separator means the same folder.
    /// The separators are trimmed by hand rather than with Path.TrimEndingDirectorySeparator,
    /// which only knows the separator of the platform it is running on - and this logic is
    /// exercised on Linux, against Windows paths.
    /// </summary>
    private static bool Matches(string entry, string directory) =>
        string.Equals(Trim(Environment.ExpandEnvironmentVariables(entry)), Trim(directory), StringComparison.OrdinalIgnoreCase);

    private static string Trim(string path) => path.TrimEnd('\\', '/');

    public static void Register() => Apply(WithEntry);

    public static void Unregister() => Apply(WithoutEntry);

    private static void Apply(Func<string?, string, string, string?> change)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            if (Resolve(AppContext.BaseDirectory, File.Exists) is not { } installed)
                return;

            using var environment = Registry.CurrentUser.CreateSubKey("Environment");
            if (Apply(environment, path => change(path, installed.Command, installed.Stub)))
                TellEverybody();
        }
        catch (Exception)
        {
            // An installer hook that throws leaves a half-installed app behind. A missing PATH
            // entry is a documented manual step; a failed install is not.
        }
    }

    /// <summary>
    /// Not through <see cref="Environment"/>: that reads %USERPROFILE%\bin as the folder it stands for today and
    /// writes it back like that, and every entry of the user is rewritten for the sake of ours.
    /// </summary>
    internal static bool Apply(RegistryKey environment, Func<string?, string?> change)
    {
        const string name = "Path";
        var value = environment.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        var path = value as string;

        // Something that is there and no text is not ours to replace.
        if (value is not null && path is null || change(path) is not { } updated)
            return false;

        environment.SetValue(name, updated, path is null ? RegistryValueKind.ExpandString : environment.GetValueKind(name));
        return true;
    }

    /// <summary>Or a new terminal would have the old PATH until the next time somebody signs in.</summary>
    private static void TellEverybody()
    {
        const nint everybody = 0xFFFF;
        const uint settingsHaveChanged = 0x001A;
        const uint butNotWhoeverHangs = 0x0002;
        SendMessageTimeout(everybody, settingsHaveChanged, 0, "Environment", butNotWhoeverHangs, 1000, out _);
    }

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendMessageTimeout(nint window, uint message, nint wParam, string lParam, uint flags, uint timeout, out nint result);
}
