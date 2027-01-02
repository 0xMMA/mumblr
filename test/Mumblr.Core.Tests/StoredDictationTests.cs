using Mumblr.Core.Audio;
using Mumblr.Core.Documents;

namespace Mumblr.Core.Tests;

/// <summary>What may go when somebody tidies up, and above all what may not.</summary>
public sealed class StoredDictationTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("mumblr-stored-").FullName;
    private readonly List<string> recycled = [];

    private string At(string name) => Path.Combine(folder, name);

    private string Write(string name, string text = "")
    {
        File.WriteAllText(At(name), text);
        return At(name);
    }

    private string Record(string stamp, string? text = "Gesagt.", string? page = "Gesagt.")
    {
        File.WriteAllBytes(At($"dictated-{stamp}.wav"), WavWriter.ToWavBytes(new byte[PcmFormat.BytesPerSecond]));
        if (text is not null)
            RawFile.Append(At($"dictated-{stamp}.raw.md"), text);
        if (page is not null)
            Write($"dictated-{stamp}.md", page);
        return At($"dictated-{stamp}.md");
    }

    private IReadOnlyList<StoredDictation> Found(string? ours = null) => StoredDictation.In(folder, ours);

    private void Recycle(IReadOnlyList<string> paths)
    {
        foreach (var path in paths)
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            recycled.Add(Path.GetFileName(path));
        }
    }

    [Fact]
    public void All_files_of_a_recording_go_together_and_the_audio_first()
    {
        var markdown = Record("20261231-100000");
        new RecordingNote { Missing = [new MissingStretch(0, 3200, null)] }.Save(markdown);

        var it = Found().ShouldHaveSingleItem();
        it.Files.Select(Path.GetFileName).ShouldBe(
            ["dictated-20261231-100000.wav", "dictated-20261231-100000.raw.md", "dictated-20261231-100000.md", "dictated-20261231-100000.missing.json"]);
        it.Bytes.ShouldBe(it.Files.Sum(file => new FileInfo(file).Length));
        it.IsMissingText.ShouldBeTrue();
        it.IsEmpty.ShouldBeFalse();
    }

    [Fact]
    public void Nothing_is_touched_that_mumblr_has_not_written()
    {
        Record("20261231-100000-1");
        string[] others =
        [
            "dictated-20261231-100000-1.txt", "dictated-20261231-100000-1.md.bak", "dictated-20261231-100000-1 (copy).md",
            "dictated-notes.md", "dictated-20269931-100000.md", "my-dictated-20261231-100000.md", "README.md", "config.json",
        ];
        foreach (var other in others)
            Write(other);
        Directory.CreateDirectory(At("dictated-20261231-110000.md"));

        StoredDictation.PutAway(Found(), Recycle).ShouldBeEmpty();

        recycled.ShouldBe(["dictated-20261231-100000-1.wav", "dictated-20261231-100000-1.raw.md", "dictated-20261231-100000-1.md"]);
        others.ShouldAllBe(other => File.Exists(At(other)));
    }

    [Fact]
    public void An_empty_page_goes_and_one_that_was_typed_does_not()
    {
        Write("dictated-20261231-100000.md");
        Write("dictated-20261231-110000.md", "Typed, and in no list.");
        File.WriteAllBytes(At("dictated-20261231-120000.wav"), WavWriter.ToWavBytes([]));
        Write("dictated-20261231-120000.md");

        Found().Select(it => (Path.GetFileName(it.MarkdownPath), it.IsEmpty)).ShouldBe(
            [("dictated-20261231-100000.md", true), ("dictated-20261231-120000.md", true)], ignoreOrder: true);
    }

    [Fact]
    public void What_a_window_has_open_is_not_even_offered()
    {
        var ours = Record("20261231-100000");
        var theirs = Record("20261231-110000");
        var free = Record("20261231-120000");
        using var claim = DictationClaim.TryTake(theirs);

        Found(ours).Select(it => it.MarkdownPath).ShouldBe([free]);
    }

    [Fact]
    public void Nor_taken_when_a_window_opens_it_in_the_meantime()
    {
        var theirs = Record("20261231-100000");
        var free = Record("20261231-110000");
        var chosen = Found();
        using var claim = DictationClaim.TryTake(theirs);

        StoredDictation.PutAway(chosen, Recycle).ShouldHaveSingleItem().MarkdownPath.ShouldBe(theirs);
        File.Exists(free).ShouldBeFalse();
        Recording.Read(theirs, ours: theirs)!.State.ShouldBe(RecordingState.Complete);
    }

    [Fact]
    public void One_that_a_player_has_open_stays_with_everything()
    {
        var played = Record("20261231-100000");
        var chosen = Found();
        using (new FileStream(Path.ChangeExtension(played, ".wav"), FileMode.Open, FileAccess.Read, FileShare.Read))
            StoredDictation.PutAway(chosen, Recycle).ShouldHaveSingleItem();

        // Its text gone and its audio not, it would be listed as missing.
        recycled.ShouldBeEmpty();
        StoredDictation.PutAway(chosen, Recycle).ShouldBeEmpty();
    }

    [Fact]
    public void An_empty_page_somebody_has_written_on_since_stays()
    {
        var page = Write("dictated-20261231-100000.md");
        var chosen = Found();
        File.WriteAllText(page, "Now there is something.");

        StoredDictation.PutAway(chosen, Recycle).ShouldHaveSingleItem();
        recycled.ShouldBeEmpty();
    }

    [Fact]
    public void Nor_one_somebody_has_recorded_into()
    {
        Write("dictated-20261231-100000.md");
        var chosen = Found();
        Record("20261231-100000");

        StoredDictation.PutAway(chosen, Recycle).ShouldHaveSingleItem();
        recycled.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Nor_one_that_was_used_after_it_was_counted(bool isWrittenOn)
    {
        var markdown = Record("20200101-100000");
        var chosen = Found();
        if (isWrittenOn)
            File.SetLastWriteTime(markdown, DateTime.Now.AddMinutes(1));
        else
            new RecordingNote { Missing = [new MissingStretch(0, 3200, null)] }.Save(markdown);

        StoredDictation.PutAway(chosen, Recycle).ShouldHaveSingleItem();
        recycled.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("no words")]
    [InlineData("done")]
    [InlineData("missing")]
    public void What_was_typed_stays_also_beside_audio_without_a_word(string note)
    {
        var markdown = Record("20261231-100000", text: null, page: "Typed, after one slip onto Record.");
        if (note != "missing")
            new RecordingNote { NoWords = note == "no words", Done = note == "done" }.Save(markdown);

        StoredDictation.PutAway(Found(), Recycle).ShouldBeEmpty();

        File.ReadAllText(markdown).ShouldBe("Typed, after one slip onto Record.");
        Directory.GetFiles(folder).ShouldBe([markdown]);
        Found().ShouldBeEmpty();
    }

    [Fact]
    public void While_it_goes_no_window_can_take_it()
    {
        var markdown = Record("20261231-100000");
        StoredDictation.PutAway(Found(), _ => DictationClaim.TryTake(markdown).ShouldBeNull());

        using var afterwards = DictationClaim.TryTake(markdown);
        afterwards.ShouldNotBeNull();
    }

    [Fact]
    public void How_old_it_is_counts_from_its_last_use_and_a_note_is_none()
    {
        var markdown = Record("20200101-100000");
        foreach (var file in Directory.GetFiles(folder))
        {
            File.SetAttributes(file, FileAttributes.Normal);
            File.SetLastWriteTime(file, new DateTime(2020, 1, 20));
        }

        new RecordingNote { Done = true }.Save(markdown);
        Found().ShouldHaveSingleItem().LastUsed.ShouldBe(new DateTime(2020, 1, 20));

        // A clock that was wrong when it was written must not make it older than its name.
        foreach (var file in Directory.GetFiles(folder))
            File.SetLastWriteTime(file, new DateTime(1999, 1, 1));
        Found().ShouldHaveSingleItem().LastUsed.ShouldBe(new DateTime(2020, 1, 1, 10, 0, 0));
    }

    [Fact]
    public void A_folder_that_is_not_there_has_nothing() => StoredDictation.In(At("nowhere"), null).ShouldBeEmpty();

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(folder))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }
}
