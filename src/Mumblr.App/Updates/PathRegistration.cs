using System;
using System.IO;
using System.Linq;

namespace Mumblr.App.Updates;

/// <summary>
/// Puts the installed mumblr on the user's PATH, and takes it off again on uninstall.
///
/// The whole product is a command you type in a repo folder - `mumblr .` - and neither the
/// installer nor an unzipped portable build gave you that command. Velopack does not touch PATH,
/// so the app has to.
/// </summary>
internal static class PathRegistration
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
        string.Equals(Trim(entry), Trim(directory), StringComparison.OrdinalIgnoreCase);

    private static string Trim(string path) => path.TrimEnd('\\', '/');

    public static void Register()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Apply((command, stub) => WithEntry(Read(), command, stub));
    }

    public static void Unregister()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Apply((command, stub) => WithoutEntry(Read(), command, stub));
    }

    private static void Apply(Func<string, string, string?> change)
    {
        try
        {
            if (Resolve(AppContext.BaseDirectory, File.Exists) is not { } installed)
                return;

            if (change(installed.Command, installed.Stub) is { } updated)
                Environment.SetEnvironmentVariable("Path", updated, EnvironmentVariableTarget.User);
        }
        catch (Exception)
        {
            // An installer hook that throws leaves a half-installed app behind. A missing PATH
            // entry is a documented manual step; a failed install is not.
        }
    }

    private static string? Read() =>
        Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User);
}
