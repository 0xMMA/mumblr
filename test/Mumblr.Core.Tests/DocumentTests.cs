using Mumblr.Core.Config;
using Mumblr.Core.Documents;
using Mumblr.Core.Hotkeys;

namespace Mumblr.Core.Tests;

public class DictationDocumentTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"mumblr-{Guid.NewGuid():N}");

    [Fact]
    public void A_cleared_page_starts_a_new_original_and_the_raw_file_keeps_both()
    {
        var document = DictationDocument.Create(directory);
        document.BeginTake();
        document.AppendRaw("Erster Gedanke.");

        document.BeginPage();
        document.RawText.ShouldBeEmpty();

        document.BeginTake();
        document.AppendRaw("Zweiter.");
        document.AppendRaw("Geht weiter.");
        document.RawText.ShouldBe("Zweiter. Geht weiter.");
        File.ReadAllText(document.RawPath).ShouldBe("Erster Gedanke.\n\nZweiter. Geht weiter.");

        document.RejoinPage();
        document.RawText.ShouldBe("Erster Gedanke.\n\nZweiter. Geht weiter.");

        // One undo for one clear.
        document.RejoinPage();
        document.RawText.ShouldBe("Erster Gedanke.\n\nZweiter. Geht weiter.");
    }

    [Fact]
    public void Clearing_a_page_nothing_was_said_on_leaves_no_gap_in_the_raw_file()
    {
        var document = DictationDocument.Create(directory);

        document.BeginPage();
        document.AppendRaw("Gesagt.");

        File.ReadAllText(document.RawPath).ShouldBe("Gesagt.");
        document.RejoinPage();
        document.RawText.ShouldBe("Gesagt.");
    }

    [Fact]
    public void What_another_program_wrote_is_told_from_what_this_window_did()
    {
        var document = DictationDocument.Create(directory);
        document.ReadOutsideChange().ShouldBeNull();

        document.Flush("Von hier.");
        document.ReadOutsideChange().ShouldBeNull();

        File.WriteAllText(document.MarkdownPath, "Von dort.");
        document.ReadOutsideChange().ShouldBe("Von dort.");
        document.Accept("Von dort.");
        document.ReadOutsideChange().ShouldBeNull();

        // Claude's edit is read, and with that it is no surprise any more.
        File.WriteAllText(document.MarkdownPath, "Von Claude.");
        document.Read().ShouldBe("Von Claude.");
        document.ReadOutsideChange().ShouldBeNull();

        File.Delete(document.MarkdownPath);
        document.ReadOutsideChange().ShouldBeNull();
    }

    [Fact]
    public void Creates_the_markdown_file_immediately()
    {
        var document = DictationDocument.Create(directory, new DateTimeOffset(2026, 9, 4, 12, 0, 0, TimeSpan.Zero));

        Path.GetFileName(document.MarkdownPath).ShouldStartWith("dictated-");
        Path.GetExtension(document.MarkdownPath).ShouldBe(".md");
        File.Exists(document.MarkdownPath).ShouldBeTrue();
    }

    [Fact]
    public void Puts_the_wav_next_to_the_markdown()
    {
        var document = DictationDocument.Create(directory);

        Path.GetDirectoryName(document.WavPath).ShouldBe(Path.GetDirectoryName(document.MarkdownPath));
        Path.GetFileNameWithoutExtension(document.WavPath)
            .ShouldBe(Path.GetFileNameWithoutExtension(document.MarkdownPath));
    }

    [Fact]
    public void A_second_document_in_the_same_second_gets_its_own_name()
    {
        var now = new DateTimeOffset(2026, 9, 4, 12, 0, 0, TimeSpan.Zero);

        var first = DictationDocument.Create(directory, now);
        var second = DictationDocument.Create(directory, now);

        second.MarkdownPath.ShouldNotBe(first.MarkdownPath);
    }

    [Fact]
    public void A_recording_without_its_markdown_keeps_its_name_to_itself()
    {
        // The hour that comes twice in autumn, after a window that closed on an empty page.
        var now = new DateTimeOffset(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(2));
        var first = DictationDocument.Create(directory, now);
        File.WriteAllText(first.WavPath, "audio");
        first.DiscardIfEmpty().ShouldBeTrue();

        var second = DictationDocument.Create(directory, now.AddHours(1).ToOffset(TimeSpan.FromHours(1)));
        second.WavPath.ShouldNotBe(first.WavPath);
        second.AppendRaw("Gesagt.");
        second.DiscardIfEmpty().ShouldBeTrue();

        var third = DictationDocument.Create(directory, now);
        third.RawPath.ShouldNotBe(second.RawPath);
        third.WavPath.ShouldNotBe(first.WavPath);
    }

    [Fact]
    public void Only_an_empty_file_is_discarded()
    {
        var document = DictationDocument.Create(directory);

        // Goes by the disk: this window knows nothing of it yet.
        File.WriteAllText(document.MarkdownPath, "Von dort.");
        document.DiscardIfEmpty().ShouldBeFalse();
        File.ReadAllText(document.MarkdownPath).ShouldBe("Von dort.");

        File.WriteAllText(document.MarkdownPath, string.Empty);
        document.DiscardIfEmpty().ShouldBeTrue();
        File.Exists(document.MarkdownPath).ShouldBeFalse();

        document.DiscardIfEmpty().ShouldBeFalse("there is nothing left to discard");
    }

    [Fact]
    public void An_empty_file_another_program_only_reads_is_discarded()
    {
        var document = DictationDocument.Create(directory);

        using (new FileStream(document.MarkdownPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            document.DiscardIfEmpty().ShouldBeTrue();

        File.Exists(document.MarkdownPath).ShouldBeFalse();
    }

    [Fact]
    public void Windows_that_start_at_the_same_moment_never_share_a_file()
    {
        var now = new DateTimeOffset(2026, 9, 4, 12, 0, 0, TimeSpan.Zero);

        var paths = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, 50, _ => paths.Add(DictationDocument.Create(directory, now).MarkdownPath));

        paths.Distinct().Count().ShouldBe(50);
    }

    [Fact]
    public void An_empty_file_another_program_is_about_to_write_is_kept()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to open what somebody else is writing.");
        var document = DictationDocument.Create(directory);

        using (var theirs = new FileStream(document.MarkdownPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            document.DiscardIfEmpty().ShouldBeFalse();
            theirs.Write("Von dort."u8);
        }

        File.ReadAllText(document.MarkdownPath).ShouldBe("Von dort.");
    }

    [Fact]
    public void Appends_every_segment_to_a_raw_file_next_to_the_markdown()
    {
        var document = DictationDocument.Create(directory);

        document.AppendRaw("erster Satz");
        document.AppendRaw("zweiter Satz");

        Path.GetFileName(document.RawPath).ShouldBe(Path.GetFileNameWithoutExtension(document.MarkdownPath) + ".raw.md");
        document.RawText.ShouldBe("erster Satz zweiter Satz");
        File.ReadAllText(document.RawPath).ShouldBe("erster Satz zweiter Satz");
    }

    [Fact]
    public void A_new_take_starts_a_paragraph_in_the_raw_file()
    {
        var document = DictationDocument.Create(directory);

        document.BeginTake();
        document.AppendRaw("eins");
        document.BeginTake();
        document.AppendRaw("zwei");

        document.RawText.ShouldBe("eins\n\nzwei");
    }

    [Fact]
    public void The_raw_file_is_read_only_between_appends()
    {
        // The one file that exists to recover from a bad command must not be editable by one.
        var document = DictationDocument.Create(directory);

        document.AppendRaw("eins");
        (File.GetAttributes(document.RawPath) & FileAttributes.ReadOnly).ShouldBe(FileAttributes.ReadOnly);

        document.AppendRaw("zwei");
        File.ReadAllText(document.RawPath).ShouldBe("eins zwei");
        (File.GetAttributes(document.RawPath) & FileAttributes.ReadOnly).ShouldBe(FileAttributes.ReadOnly);
    }

    [Fact]
    public void A_failed_raw_write_leaves_the_in_memory_mirror_untouched()
    {
        var document = DictationDocument.Create(directory);
        Directory.CreateDirectory(document.RawPath); // a directory where the file should go

        Should.Throw<UnauthorizedAccessException>(() => document.AppendRaw("eins"));

        document.RawText.ShouldBe(string.Empty);
    }

    [Fact]
    public void The_raw_file_does_not_exist_until_something_was_said()
    {
        var document = DictationDocument.Create(directory);

        File.Exists(document.RawPath).ShouldBeFalse();
        document.RawText.ShouldBe(string.Empty);
    }

    [Fact]
    public void Flush_and_read_round_trip_the_buffer()
    {
        var document = DictationDocument.Create(directory);

        document.Flush("erste Zeile");

        document.Read().ShouldBe("erste Zeile");
    }

    [Fact]
    public void What_a_write_of_our_own_left_half_done_is_not_somebody_else_s_change()
    {
        var document = DictationDocument.Create(directory);
        document.Flush("Eins.");
        File.Delete(document.MarkdownPath);
        Directory.CreateDirectory(document.MarkdownPath);
        Should.Throw<UnauthorizedAccessException>(() => document.Flush("Eins. Zwei. Drei."));
        Directory.Delete(document.MarkdownPath);

        File.WriteAllText(document.MarkdownPath, "Eins. Zw\uFFFD");
        document.ReadOutsideChange().ShouldBeNull();
        File.WriteAllText(document.MarkdownPath, "Eins. Anders.");
        document.ReadOutsideChange().ShouldBe("Eins. Anders.");

        document.Flush("Eins. Zwei. Drei.");
        File.WriteAllText(document.MarkdownPath, "Eins.");
        document.ReadOutsideChange().ShouldBe("Eins.");
    }

    [Fact]
    public void A_write_that_was_refused_leaves_nothing_of_our_own_behind()
    {
        var document = DictationDocument.Create(directory);
        document.Flush("Eins. Zwei.");
        File.SetAttributes(document.MarkdownPath, FileAttributes.ReadOnly);
        Should.Throw<UnauthorizedAccessException>(() => document.Flush("Eins. Zwei. Drei."));
        File.SetAttributes(document.MarkdownPath, FileAttributes.Normal);

        File.WriteAllText(document.MarkdownPath, "Eins.");
        document.ReadOutsideChange().ShouldBe("Eins.", "somebody took the end off");
    }

    public void Dispose() => TestDirectories.Delete(directory);
}
