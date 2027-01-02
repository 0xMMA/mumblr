using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Mumblr.App.Files;

namespace Mumblr.App.Tests;

/// <summary>The real one, and only where there is one. Nothing but this shows that a file is in it and not gone.</summary>
public sealed class RecycleBinTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("mumblr-recycle-").FullName;

    private string Write(string name, bool readOnly = false)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, name);
        if (readOnly)
            File.SetAttributes(path, FileAttributes.ReadOnly);
        return path;
    }

    /// <summary>Each file in the bin has one beside it that says where it was.</summary>
    private static List<string> NotesAbout(string path) =>
    [
        .. new DirectoryInfo(Path.Combine(Path.GetPathRoot(path)!, "$Recycle.Bin"))
            .EnumerateFiles("$I*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
            .Where(note => Encoding.Unicode.GetString(File.ReadAllBytes(note.FullName)).Contains(path, StringComparison.OrdinalIgnoreCase))
            .Select(note => note.FullName),
    ];

    [Fact]
    public void What_is_deleted_is_in_the_recycle_bin()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the recycle bin of Windows");
        string[] paths = [Write("dictated-20261231-100000.wav"), Write("dictated-20261231-100000.raw.md", readOnly: true), Write("Übung & Co.md")];

        RecycleBin.Move(paths);

        foreach (var path in paths)
        {
            File.Exists(path).ShouldBeFalse();
            var note = NotesAbout(path).ShouldHaveSingleItem();
            var content = note.Replace("$I", "$R");
            File.ReadAllText(content).ShouldBe(Path.GetFileName(path));
            File.SetAttributes(content, FileAttributes.Normal);
            File.Delete(content);
            File.Delete(note);
        }
    }

    [Fact]
    public void What_cannot_go_there_is_not_deleted()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the recycle bin of Windows");
        var path = Write("dictated-20261231-100000.wav");

        // The same file by way of the network, where there is none.
        var overThere = $@"\\localhost\{path[0]}${path[2..]}";
        Assert.SkipUnless(File.Exists(overThere), "needs the administrative share");

        Should.Throw<IOException>(() => RecycleBin.Move([overThere])).Message.ShouldStartWith("The recycle bin does not take it.");
        File.Exists(path).ShouldBeTrue();
    }

    [Fact]
    public void The_text_does_not_go_without_its_audio()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the recycle bin of Windows");
        string[] paths = [Write("dictated-20261231-100000.wav"), Write("dictated-20261231-100000.raw.md"), Write("dictated-20261231-100000.md")];

        // A player that came after everybody had looked.
        using (new FileStream(paths[0], FileMode.Open, FileAccess.Read, FileShare.Read))
            Should.Throw<IOException>(() => RecycleBin.Move(paths)).Message.ShouldStartWith("A file could not be moved.");
        paths.ShouldAllBe(path => File.Exists(path));
    }

    /// <summary>
    /// What is set for the bin of a drive, and what a company sets for all of them. Changes that for whoever runs it, so
    /// only on a runner.
    /// </summary>
    [Theory]
    [InlineData("NukeOnDelete", 1)]
    [InlineData("MaxCapacity", 4)]
    [InlineData("NoRecycleFiles", 1)]
    public void Nor_what_it_has_no_room_for_or_when_it_is_switched_off(string setting, int value)
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null)
        {
            Assert.Skip("a runner with Windows");
            return;
        }

        // Each of them would fit, and both together do not.
        string[] paths = [Write("dictated-20261231-100000.wav"), Write("dictated-20261231-110000.wav")];
        foreach (var path in paths)
            File.WriteAllBytes(path, new byte[3_000_000]);

        var volume = new char[60];
        GetVolumeNameForVolumeMountPoint(Path.GetPathRoot(folder)!, volume, volume.Length).ShouldBeTrue();
        const string windows = @"Software\Microsoft\Windows\CurrentVersion";
        using var key = Registry.CurrentUser.CreateSubKey(
            setting == "NoRecycleFiles" ? $@"{windows}\Policies\Explorer" : $@"{windows}\Explorer\BitBucket\Volume\{{{new string(volume).Split('{', '}')[1]}}}");
        var before = key.GetValue(setting);
        key.SetValue(setting, value, RegistryValueKind.DWord);
        try
        {
            Should.Throw<IOException>(() => RecycleBin.Move(paths));
            paths.ShouldAllBe(path => File.Exists(path));
        }
        finally
        {
            if (before is null)
                key.DeleteValue(setting);
            else
                key.SetValue(setting, before, RegistryValueKind.DWord);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string root, [Out] char[] name, int length);

    [Fact]
    public void Elsewhere_it_says_so_and_leaves_everything()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "there is one");
        var path = Write("dictated-20261231-100000.wav");
        Should.Throw<PlatformNotSupportedException>(() => RecycleBin.Move([path]));
        File.Exists(path).ShouldBeTrue();
    }

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(folder))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }
}
