using Mumblr.Core.Audio;
using Mumblr.Core.Documents;

namespace Mumblr.Core.Tests;

/// <summary>What the files in a folder say about the recordings in it.</summary>
public sealed class RecordingTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"mumblr-{Guid.NewGuid():N}");

    public RecordingTests() => Directory.CreateDirectory(directory);

    private string Md(string name) => Path.Combine(directory, name + ".md");

    private string Record(string name, double seconds = 1, string? text = null)
    {
        File.WriteAllBytes(Path.Combine(directory, name + ".wav"), WavWriter.ToWavBytes(new byte[(int)(seconds * PcmFormat.BytesPerSecond)]));
        if (text is not null)
            RawFile.Append(Path.Combine(directory, name + ".raw.md"), text);
        return Md(name);
    }

    private Recording Only() => Recording.In(directory).ShouldHaveSingleItem();

    [Fact]
    public void Lists_what_was_recorded_newest_first()
    {
        Record("dictated-20261231-235959", 5, "Alt.");
        Record("dictated-20270101-080000", 83.5, "Guten\n\nMorgen,   zusammen.");
        Record("dictated-20270101-080000-1", 1, "Im selben Moment.");

        // Not ours, or nothing that was said.
        File.WriteAllText(Md("dictated-20270101-090000"), "Nur getippt.");
        File.WriteAllText(Md("dictated-20270101-100000"), string.Empty);
        Record("dictated-20270101-110000", 0);
        Record("meeting", 5);
        Record("dictated-by-hand", 5);
        File.WriteAllText(Path.Combine(directory, "dictated-20270101-120000.txt"), "x");

        var found = Recording.In(directory);

        found.Select(r => Path.GetFileNameWithoutExtension(r.MarkdownPath)).ShouldBe(
            ["dictated-20270101-080000-1", "dictated-20270101-080000", "dictated-20261231-235959"]);
        found[1].Started.ShouldBe(new DateTime(2027, 1, 1, 8, 0, 0));
        found[1].Length.ShouldBe(TimeSpan.FromSeconds(83.5));
        found[1].Beginning.ShouldBe("Guten Morgen, zusammen.");
        found[1].State.ShouldBe(RecordingState.Complete);
        found[1].Missing.ShouldBeEmpty();
        Recording.In(Path.Combine(directory, "nowhere")).ShouldBeEmpty();
    }

    [Fact]
    public void A_recording_from_before_the_notes_is_missing_when_it_has_no_text()
    {
        Record("dictated-20270101-080000", 600);

        Only().State.ShouldBe(RecordingState.Missing);
        Only().Missing.ShouldBe([new MissingStretch(0, null, null)]);
        Recording.CountMissing(directory).ShouldBe(0, "it may have been silent, and nobody wants to hear of that at every start");
    }

    [Fact]
    public void Text_whose_audio_was_deleted_has_nothing_to_fetch()
    {
        var markdown = Record("dictated-20270101-080000", 1, "Da.");
        new RecordingNote { Missing = [new MissingStretch(0, null, null)] }.Save(markdown);
        File.Delete(Path.ChangeExtension(markdown, ".wav"));

        Only().State.ShouldBe(RecordingState.Complete);
        Only().Length.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void The_note_says_what_is_missing_and_goes_when_nothing_is()
    {
        var markdown = Record("dictated-20270101-080000", 10, "Der Anfang.");
        MissingStretch[] missing = [new(32000, 64000, "Your credits are used up"), new(96000, null, null)];

        new RecordingNote { Missing = missing }.Save(markdown);
        Only().State.ShouldBe(RecordingState.MissingInPart);
        Only().Missing.ShouldBe(missing);
        Recording.CountMissing(directory).ShouldBe(1);

        new RecordingNote().Save(markdown);
        File.Exists(RecordingNote.PathFor(markdown)).ShouldBeFalse();
        Only().State.ShouldBe(RecordingState.Complete);
        Recording.CountMissing(directory).ShouldBe(0);
    }

    [Fact]
    public void A_stretch_behind_the_end_of_the_audio_is_not_asked_for()
    {
        var markdown = Record("dictated-20270101-080000", 1, "Da.");

        new RecordingNote { Missing = [new MissingStretch(32000, 64000, null)] }.Save(markdown);

        Only().State.ShouldBe(RecordingState.Complete);
    }

    [Fact]
    public void One_that_is_done_or_silent_bothers_nobody_and_can_still_be_fetched()
    {
        var markdown = Record("dictated-20270101-080000");

        new RecordingNote { NoWords = true }.Save(markdown);
        Only().State.ShouldBe(RecordingState.NoWords);
        Only().Missing.Count.ShouldBe(1);

        new RecordingNote { Done = true }.Save(markdown);
        Only().State.ShouldBe(RecordingState.Done);
        Only().Missing.Count.ShouldBe(1);
        Recording.CountMissing(directory).ShouldBe(0);

        // Something was said in it after all.
        RawFile.Append(Path.ChangeExtension(markdown, ".raw.md"), "Doch.");
        Only().State.ShouldBe(RecordingState.Complete);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"missing\": [ { \"fr")]
    [InlineData("null")]
    public void A_note_the_disk_cut_off_still_says_that_something_is_missing(string left)
    {
        var markdown = Record("dictated-20270101-080000", 1, "Da.");
        File.WriteAllText(RecordingNote.PathFor(markdown), left);

        Only().State.ShouldBe(RecordingState.MissingInPart);
        Only().Missing.ShouldBe([new MissingStretch(0, null, null)]);
    }

    [Fact]
    public void A_note_somebody_is_reading_is_written_all_the_same()
    {
        // A virus scanner, which shares less than we do. Only Windows holds anybody up for it.
        var markdown = Record("dictated-20270101-080000", 1, "Da.");
        new RecordingNote { Done = true }.Save(markdown);

        Hold();
        new RecordingNote { NoWords = true }.Save(markdown);
        RecordingNote.Read(markdown)!.NoWords.ShouldBeTrue();

        Hold();
        new RecordingNote().Save(markdown);
        RecordingNote.Read(markdown).ShouldBeNull();
        Directory.GetFiles(directory, "*.tmp").ShouldBeEmpty();

        void Hold()
        {
            var reader = new FileStream(RecordingNote.PathFor(markdown), FileMode.Open, FileAccess.Read, FileShare.Read);
            new Thread(() =>
            {
                Thread.Sleep(15);
                reader.Dispose();
            }).Start();
        }
    }

    [Fact]
    public void Text_that_cannot_be_read_is_not_text_that_is_missing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Elsewhere a file can be read by everybody.");
        var markdown = Record("dictated-20270101-080000", 1, "Da.");

        using (new FileStream(Path.ChangeExtension(markdown, ".raw.md"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Only().State.ShouldBe(RecordingState.Complete);
            Only().Beginning.ShouldBeEmpty();
        }
    }

    [Fact]
    public void A_dictation_that_is_taken_is_in_use_for_everybody_else()
    {
        var markdown = Record("dictated-20270101-080000");

        using (var claim = DictationClaim.TryTake(markdown))
        {
            claim.ShouldNotBeNull();
            DictationClaim.TryTake(markdown).ShouldBeNull();
            DictationClaim.IsTaken(markdown).ShouldBeTrue("asking twice must not let go of it");
            Only().State.ShouldBe(RecordingState.InUse);
            Recording.In(directory, ours: markdown).ShouldHaveSingleItem().State.ShouldBe(RecordingState.Missing);
        }

        DictationClaim.IsTaken(markdown).ShouldBeFalse();
        Only().State.ShouldBe(RecordingState.Missing);
    }

    [Fact]
    public void One_an_older_window_is_recording_into_is_in_use_too()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows says that a file is being written.");
        var markdown = Record("dictated-20270101-080000");

        using (new FileStream(Path.ChangeExtension(markdown, ".wav"), FileMode.Open, FileAccess.Write, FileShare.Read))
            Only().State.ShouldBe(RecordingState.InUse);
    }

    [Fact]
    public void Text_that_was_fetched_is_a_paragraph_of_its_own_in_a_file_nobody_edits()
    {
        var raw = Path.Combine(directory, "dictated-20270101-080000.raw.md");

        RawFile.AppendParagraph(raw, "Eins.");
        RawFile.AppendParagraph(raw, "Zwei.");

        File.ReadAllText(raw).ShouldBe("Eins.\n\nZwei.");
        (File.GetAttributes(raw) & FileAttributes.ReadOnly).ShouldBe(FileAttributes.ReadOnly);
    }

    public void Dispose() => TestDirectories.Delete(directory);
}
