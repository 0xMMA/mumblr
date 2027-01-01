using System.Text;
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
