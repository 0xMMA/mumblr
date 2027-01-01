using Mumblr.App.Updates;
namespace Mumblr.App.Tests;

public class ProgramTests
{
    // The test host runs *from* the build output, so the real application directory is the working
    // directory here and the install-folder guard would fire on every case. These tests are about
    // argument parsing, so they name an application directory that is somewhere else entirely.
    private static readonly string Elsewhere = Path.Combine(Path.GetTempPath(), "mumblr-install", "current");

    private static string Resolve(string[] args, string? currentDirectory = null) =>
        Program.ResolveTargetDirectory(args, currentDirectory ?? Directory.GetCurrentDirectory(), Elsewhere);

    [Fact]
    public void A_dot_means_the_current_directory()
    {
        Resolve(["."]).ShouldBe(Directory.GetCurrentDirectory());
    }

    [Fact]
    public void No_argument_means_the_current_directory()
    {
        Resolve([]).ShouldBe(Directory.GetCurrentDirectory());
    }

    [Fact]
    public void An_explicit_folder_is_resolved_to_an_absolute_path()
    {
        var temp = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);

        var resolved = Resolve([temp]);

        Path.IsPathRooted(resolved).ShouldBeTrue();
        resolved.TrimEnd(Path.DirectorySeparatorChar).ShouldBe(temp);
    }

    [Fact]
    public void Velopack_and_other_switches_are_not_mistaken_for_a_folder()
    {
        Resolve(["--veloapp-install", "1.0.0"]).ShouldBe(Directory.GetCurrentDirectory());
    }

    [Fact]
    public void The_install_folder_is_never_the_target()
    {
        // Started from the shortcut, the working directory is the Velopack `current` folder, which
        // the next update replaces wholesale - a dictation written there is deleted by the first
        // update that lands.
        var app = Path.Combine(Path.GetTempPath(), "mumblr-app", "current");

        var resolved = Program.ResolveTargetDirectory([], currentDirectory: app, applicationDirectory: app);

        // Only that it points somewhere else. Resolving must not create anything - asserting the
        // directory exists is what made this test pass locally on a folder an earlier run had
        // left behind, and fail on a clean machine.
        resolved.ShouldNotBe(app);
        Path.IsPathRooted(resolved).ShouldBeTrue();
        Program.IsInsideApplicationDirectory(resolved, app).ShouldBeFalse();
    }

    [Fact]
    public void A_folder_below_the_install_folder_is_refused_too()
    {
        var app = Path.Combine(Path.GetTempPath(), "mumblr-app", "current");
        var inside = Path.Combine(app, "notes");

        Program.ResolveTargetDirectory([inside], currentDirectory: app, applicationDirectory: app)
            .ShouldNotBe(inside);
    }

    [Fact]
    public void A_folder_that_merely_starts_with_the_same_characters_is_still_allowed()
    {
        // "current-notes" is a sibling of "current", not a child of it.
        var app = Path.Combine(Path.GetTempPath(), "mumblr-app", "current");
        var sibling = Path.Combine(Path.GetTempPath(), "mumblr-app", "current-notes");

        Program.ResolveTargetDirectory([sibling], currentDirectory: app, applicationDirectory: app)
            .ShouldBe(sibling);
    }

    [Fact]
    public void The_path_entry_is_the_one_for_the_console()
    {
        // The stub one level up, which it used to be, says nothing and does not wait.
        var install = Path.Combine(Path.GetTempPath(), "mumblr-install");
        var bin = Path.Combine(install, "current", "bin");
        string[] files = [Path.Combine(install, "mumblr.exe"), Path.Combine(bin, "mumblr.exe")];

        PathRegistration.Resolve(Path.Combine(install, "current") + Path.DirectorySeparatorChar, files.Contains).ShouldBe((bin, install));
    }

    [Fact]
    public void A_layout_without_a_stub_is_left_alone()
    {
        // A plain `dotnet run`: nothing to register.
        var somewhere = Path.Combine(Path.GetTempPath(), "somewhere", "bin");

        PathRegistration.Resolve(somewhere, _ => false).ShouldBeNull();
    }

    private const string Stub = @"C:\Users\dev\AppData\Local\mumblr";
    private const string Bin = Stub + @"\current\bin";

    [Fact]
    public void The_directory_is_added_once_and_only_once()
    {
        const string existing = @"C:\Windows;C:\Windows\System32";

        var added = PathRegistration.WithEntry(existing, Bin, Stub);
        added.ShouldBe($"{existing};{Bin}");

        // Already there, in any casing or with a trailing separator: nothing to do.
        PathRegistration.WithEntry(added, Bin, Stub).ShouldBeNull();
        PathRegistration.WithEntry(added, Bin.ToUpperInvariant(), Stub).ShouldBeNull();
        PathRegistration.WithEntry(added, Bin + @"\", Stub).ShouldBeNull();
    }

    [Fact]
    public void An_update_from_before_puts_it_in_the_place_of_the_old_one()
    {
        // Behind it, the stub would go on answering.
        PathRegistration.WithEntry($@"C:\Windows;{Stub}\;C:\Tools", Bin, Stub).ShouldBe($@"C:\Windows;{Bin};C:\Tools");

        // An older mumblr that was installed over this one has added its own again.
        PathRegistration.WithEntry($@"C:\Windows;{Bin};C:\Tools;{Stub}", Bin, Stub).ShouldBe($@"C:\Windows;{Bin};C:\Tools");
    }

    [Fact]
    public void A_variable_in_the_path_stays_one()
    {
        // In this form the compiler sees it as well.
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("the registry");
            return;
        }

        var name = $@"Software\mumblr-test-{Guid.NewGuid():N}";
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(name);
        try
        {
            key.SetValue("Path", $@"%USERPROFILE%\bin;{Stub};%NOT_SET_HERE%", Microsoft.Win32.RegistryValueKind.ExpandString);

            PathRegistration.Apply(key, path => PathRegistration.WithEntry(path, Bin, Stub)).ShouldBeTrue();

            key.GetValue("Path", null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames).ShouldBe($@"%USERPROFILE%\bin;{Bin};%NOT_SET_HERE%");
            key.GetValueKind("Path").ShouldBe(Microsoft.Win32.RegistryValueKind.ExpandString);
            PathRegistration.Apply(key, path => PathRegistration.WithEntry(path, Bin, Stub)).ShouldBeFalse();

            // Somebody without any.
            key.DeleteValue("Path");
            PathRegistration.Apply(key, path => PathRegistration.WithEntry(path, Bin, Stub)).ShouldBeTrue();
            key.GetValue("Path").ShouldBe(Bin);

            // And with one that is no text.
            key.SetValue("Path", 1, Microsoft.Win32.RegistryValueKind.DWord);
            PathRegistration.Apply(key, path => PathRegistration.WithEntry(path, Bin, Stub)).ShouldBeFalse();
            key.GetValue("Path").ShouldBe(1);
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(name);
        }
    }

    [Fact]
    public void Uninstalling_removes_the_entry_and_leaves_the_rest()
    {
        PathRegistration.WithoutEntry($@"C:\Windows;{Bin};C:\Tools;{Stub}", Bin, Stub).ShouldBe(@"C:\Windows;C:\Tools");
        PathRegistration.WithoutEntry(@"C:\Windows;C:\Tools", Bin, Stub).ShouldBeNull();
    }

    [Fact]
    public void An_empty_or_missing_path_is_not_a_crash()
    {
        PathRegistration.WithEntry(null, Bin, Stub).ShouldBe(Bin);
        PathRegistration.WithEntry(string.Empty, Bin, Stub).ShouldBe(Bin);
        PathRegistration.WithoutEntry(null, Bin, Stub).ShouldBeNull();
    }

    [Fact]
    public void Which_of_the_two_is_running()
    {
        var app = Path.Combine(Path.GetTempPath(), "mumblr", "current") + Path.DirectorySeparatorChar;

        ConsoleEntry.IsConsoleEntry(Path.Combine(app, "bin", "mumblr.exe"), app).ShouldBeTrue();
        ConsoleEntry.IsConsoleEntry(Path.Combine(app, "bin", "mumblr.exe"), Path.Combine(app, "bin", "..") + Path.DirectorySeparatorChar).ShouldBeTrue();
        ConsoleEntry.IsConsoleEntry(Path.Combine(app, "mumblr.exe"), app).ShouldBeFalse();
        ConsoleEntry.IsConsoleEntry("/usr/bin/dotnet", app).ShouldBeFalse();
        ConsoleEntry.IsConsoleEntry(null, app).ShouldBeFalse();
    }

    [Fact]
    public void An_ordinary_working_directory_is_left_alone()
    {
        var repo = Path.Combine(Path.GetTempPath(), "some-repo");
        var app = Path.Combine(Path.GetTempPath(), "mumblr-app", "current");

        Program.ResolveTargetDirectory([], currentDirectory: repo, applicationDirectory: app)
            .ShouldBe(repo);
    }
}
