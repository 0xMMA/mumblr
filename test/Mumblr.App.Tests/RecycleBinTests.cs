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

    /// <summary>It changes a setting of whoever runs it, so only on a runner.</summary>
    [Theory]
    [InlineData("NukeOnDelete", 1)]
    [InlineData("MaxCapacity", 1)]
    [InlineData("MaxCapacity", 0)]
    [InlineData("MaxCapacity", 1000)]
    public void Nor_what_it_has_no_room_for_or_when_it_is_switched_off(string setting, int value)
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null)
        {
            Assert.Skip("a runner with Windows");
            return;
        }

        var path = Write("dictated-20261231-100000.wav");
        File.WriteAllBytes(path, new byte[5_000_000]);
        var volume = new char[60];
        GetVolumeNameForVolumeMountPoint(Path.GetPathRoot(path)!, volume, volume.Length).ShouldBeTrue();
        var id = new string(volume).Split('{', '}')[1];
        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{{{id}}}");
        var before = key.GetValue(setting);
        key.SetValue(setting, value, RegistryValueKind.DWord);
        try
        {
            var stopped = false;
            try
            {
                RecycleBin.Move([path]);
            }
            catch (IOException)
            {
                stopped = true;
            }

            // Whether it is still here or in the bin is Windows' affair, as long as it is one of them.
            var (isHere, isInTheBin) = (File.Exists(path), NotesAbout(path).Count == 1);
            (isHere || isInTheBin).ShouldBeTrue($"stopped: {stopped}, here: {isHere}, in the bin: {isInTheBin}, told: {string.Join(", ", RecycleBin.Told)}");
            TestContext.Current.SendDiagnosticMessage($"{setting}: stopped {stopped}, here {isHere}, in the bin {isInTheBin}, told {string.Join(", ", RecycleBin.Told)}");
            Console.WriteLine($"RECYCLE {setting}: stopped {stopped}, here {isHere}, in the bin {isInTheBin}, told {string.Join(", ", RecycleBin.Told)}");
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
    [return: MarshalAs(UnmanagedType.Bool)]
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
