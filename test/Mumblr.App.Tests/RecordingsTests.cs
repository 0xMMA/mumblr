using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mumblr.App.Updates;
using Mumblr.App.ViewModels;
using Mumblr.App.Views;
using Mumblr.Core.Audio;
using Mumblr.Core.Config;
using Mumblr.Core.Documents;
using Mumblr.Core.Stt;

namespace Mumblr.App.Tests;

/// <summary>The list of recordings: what has no text is known after its window too, and can be fetched from there.</summary>
[Collection(ApiKeyCollection.Name)]
public sealed class RecordingsTests : IDisposable
{
    private readonly string workspace = Path.Combine(Path.GetTempPath(), $"mumblr-recordings-{Guid.NewGuid():N}");
    private readonly List<string> played = [];
    private readonly List<(MainWindow Window, MainViewModel ViewModel)> open = [];
    private FakeSttEngineFactory engines = null!;
    private FakeCapture capture = null!;
    private FakeUpdateService updates = null!;
    private MainWindow window = null!;
    private MainViewModel viewModel = null!;

    public RecordingsTests()
    {
        Directory.CreateDirectory(workspace);
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, "test-key");
    }

    private async Task OpenAsync(SttMode mode = SttMode.Realtime, string? microphone = "dev-1")
    {
        var store = new ConfigStore(Path.Combine(workspace, "config.json"));
        var config = store.Load();
        config.MicrophoneDeviceId = microphone;
        config.SttMode = mode;
        config.Dictionary = new() { ["cloud code"] = "Claude Code" };
        store.Save(config);

        (engines, capture, updates) = (new(), new(), new());
        window = new MainWindow();
        viewModel = new MainViewModel(
            workspace, window, store, new FakeDeviceEnumerator(), capture, new FakeHotkeyService(), new FakeClaudeRunner(), engines, updates,
            skills: new FakeSkills(), fileWatcherFactory: (_, _, _) => new NoWatcher(), herdr: new FakeHerdr())
        {
            DoubleClick = TimeSpan.Zero,
            OpenFile = path =>
            {
                played.Add(path);
                return null;
            },
        };
        open.Add((window, viewModel));
        window.DataContext = viewModel;
        window.Show();
        viewModel.Initialize();
        await viewModel.MissingSearch;
        await SettleAsync();
    }

    private async Task SettleAsync()
    {
        for (var i = 0; i < 8; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();
        }

        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private async Task<RecordingsViewModel> ListAsync()
    {
        var list = viewModel.OpenRecordings();
        await list.RefreshAsync();
        return list;
    }

    private async Task PressRecordAsync()
    {
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await SettleAsync();
    }

    private void Say(byte sound) => capture.Emit([.. Enumerable.Repeat(sound, Recording.LeastBytes)]);

    private async Task LoseTakeAsync(byte sound = 1)
    {
        await PressRecordAsync();
        Say(sound);
        engines.Last!.Fail(new InvalidOperationException("Your ElevenLabs credits are used up"));
        await SettleAsync();
        await PressRecordAsync();
    }

    private void CloseWindow() => viewModel.Shutdown();

    /// <summary>A recording nobody has open, as an older mumblr or a closed window leaves it.</summary>
    private string Record(string stamp, string? text = null, double seconds = 1)
    {
        var markdown = Path.Combine(workspace, $"dictated-{stamp}.md");
        File.WriteAllBytes(Path.ChangeExtension(markdown, ".wav"), WavWriter.ToWavBytes(new byte[(int)(seconds * PcmFormat.BytesPerSecond)]));
        if (text is not null)
            RawFile.Append(Path.ChangeExtension(markdown, ".raw.md"), text);
        return markdown;
    }

    private static string RawOf(string markdown) => File.ReadAllText(Path.ChangeExtension(markdown, ".raw.md"));

    // ---------------------------------------------------------------- what is missing outlives the window

    [AvaloniaFact]
    public async Task What_a_closed_window_was_missing_is_fetched_from_the_next_one()
    {
        await OpenAsync();
        await LoseTakeAsync();
        var lost = viewModel.DocumentPath;
        CloseWindow();

        await OpenAsync();
        var list = await ListAsync();
        var row = list.Rows.ShouldHaveSingleItem();
        row.Status.ShouldBe("No text yet");
        row.Reason.ShouldBe("Your ElevenLabs credits are used up");
        row.NeedsSomebody.ShouldBeTrue();
        row.ShowsActions.ShouldBeTrue("nobody should have to look for it");
        row.OffersTranscribing.ShouldBeTrue();
        list.Summary.ShouldBe("1 recording, 1 with text missing");

        engines.ClipText = "Ich spreche mit cloud code.";
        await list.TranscribeAgainCommand.ExecuteAsync(row);

        RawOf(lost).ShouldBe("Ich spreche mit Claude Code.");
        File.Exists(RecordingNote.PathFor(lost)).ShouldBeFalse();
        row.Status.ShouldBeEmpty();
        row.Beginning.ShouldBe("Ich spreche mit Claude Code.");
        row.OffersTranscribing.ShouldBeFalse();
        list.Summary.ShouldBe("1 recording");
        window.Text.ShouldBeEmpty("it is another dictation's text");
    }

    [AvaloniaFact]
    public async Task What_the_window_itself_fetches_is_crossed_out()
    {
        await OpenAsync();
        await LoseTakeAsync();
        RecordingNote.Read(viewModel.DocumentPath)!.Missing.ShouldBe([new MissingStretch(0, Recording.LeastBytes, "Your ElevenLabs credits are used up")]);

        engines.ClipText = "Da.";
        await viewModel.TranscribeAgainCommand.ExecuteAsync(null);
        await SettleAsync();

        RecordingNote.Read(viewModel.DocumentPath).ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task It_is_written_down_the_moment_it_happens()
    {
        // And not when the take ends: a crash comes without notice.
        await OpenAsync();
        await PressRecordAsync();
        Say(1);
        engines.Last!.Fail(new InvalidOperationException("Weg"));
        await SettleAsync();

        RecordingNote.Read(viewModel.DocumentPath)!.Missing.ShouldBe([new MissingStretch(0, null, "Weg")]);
    }

    [AvaloniaFact]
    public async Task A_window_closed_in_the_middle_of_a_take_notes_what_did_not_come()
    {
        // Batch asks only now, and nobody is there any more to be told.
        await OpenAsync(SttMode.Batch);
        await PressRecordAsync();
        Say(1);
        engines.Last!.FailureRaisedOnStop = new InvalidOperationException("Your ElevenLabs credits are used up");

        CloseWindow();

        RecordingNote.Read(viewModel.DocumentPath)!.Missing.ShouldBe([new MissingStretch(0, Recording.LeastBytes, "Your ElevenLabs credits are used up")]);
    }

    [AvaloniaFact]
    public async Task A_window_closed_before_the_connection_was_there_notes_it_too()
    {
        await OpenAsync();
        engines.NextStart = new TaskCompletionSource();
        _ = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await SettleAsync();
        Say(1);

        CloseWindow();

        RecordingNote.Read(viewModel.DocumentPath)!.Missing.ShouldHaveSingleItem().Reason.ShouldBe("The window was closed before ElevenLabs had answered");
    }

    [AvaloniaFact]
    public async Task While_a_closing_window_waits_for_the_text_it_counts_as_missing()
    {
        // Windows signing out does not wait as long as we do.
        await OpenAsync(SttMode.Batch);
        await PressRecordAsync();
        Say(1);
        var markdown = viewModel.DocumentPath;
        engines.Last!.StopGate = new TaskCompletionSource();
        engines.Last.StopsOffTheUiThread = true;
        engines.Last.TextOnStop = "Doch noch.";
        RecordingNote? meanwhile = null;
        _ = Task.Delay(100, TestContext.Current.CancellationToken).ContinueWith(_ =>
        {
            meanwhile = RecordingNote.Read(markdown);
            engines.Last.StopGate.SetResult();
        }, TaskScheduler.Default);

        CloseWindow();

        meanwhile!.Missing.ShouldBe([new MissingStretch(0, null, null)]);
        RawOf(markdown).ShouldBe("Doch noch.");
        RecordingNote.Read(markdown).ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task What_got_onto_the_page_and_not_onto_the_disk_is_still_missing()
    {
        await OpenAsync();
        await LoseTakeAsync();
        var raw = Path.ChangeExtension(viewModel.DocumentPath, ".raw.md");
        Directory.CreateDirectory(raw);
        engines.ClipText = "Da.";

        await viewModel.TranscribeAgainCommand.ExecuteAsync(null);
        await SettleAsync();

        window.Text.ShouldBe("Da.");
        viewModel.HasLoss.ShouldBeFalse();
        RecordingNote.Read(viewModel.DocumentPath)!.Missing.Count.ShouldBe(1);
        Directory.Delete(raw);
    }

    [AvaloniaFact]
    public async Task A_window_closed_in_the_middle_of_a_take_that_went_well_leaves_no_note()
    {
        await OpenAsync();
        await PressRecordAsync();
        Say(1);
        engines.Last!.TextOnStop = "Alles da.";

        CloseWindow();

        RawOf(viewModel.DocumentPath).ShouldBe("Alles da.");
        File.Exists(RecordingNote.PathFor(viewModel.DocumentPath)).ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_take_nobody_spoke_in_is_not_called_missing()
    {
        await OpenAsync();
        await PressRecordAsync();
        Say(0);
        await PressRecordAsync();
        CloseWindow();

        await OpenAsync();
        var row = (await ListAsync()).Rows.ShouldHaveSingleItem();
        row.Status.ShouldBe("No words were heard in it");
        row.NeedsSomebody.ShouldBeFalse();
        viewModel.StatusMessage.ShouldNotContain("no text yet");
    }

    // ---------------------------------------------------------------- fetching

    [AvaloniaFact]
    public async Task Each_stretch_is_crossed_out_by_itself()
    {
        var markdown = Record("20261231-100000", "Der Anfang.", seconds: 3);
        var (first, second) = (new MissingStretch(0, 32000, null), new MissingStretch(64000, null, null));
        new RecordingNote { Missing = [first, second] }.Save(markdown);
        await OpenAsync();
        var list = await ListAsync();
        var row = list.Rows.ShouldHaveSingleItem();
        row.Status.ShouldBe("Part of the text is missing");

        var calls = 0;
        engines.ClipAnswer = _ => ++calls == 1 ? throw new InvalidOperationException("Kein Netz") : "Das Ende.";
        await list.TranscribeAgainCommand.ExecuteAsync(row);

        RawOf(markdown).ShouldBe("Der Anfang.\n\nDas Ende.");
        RecordingNote.Read(markdown)!.Missing.ShouldBe([first]);
        row.Status.ShouldBe("It did not work yet. Kein Netz.");

        engines.ClipAnswer = _ => "Die Mitte.";
        await list.TranscribeAgainCommand.ExecuteAsync(row);
        RawOf(markdown).ShouldBe("Der Anfang.\n\nDas Ende.\n\nDie Mitte.");
        row.Status.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task One_without_words_in_it_is_done()
    {
        var markdown = Record("20261231-100000");
        await OpenAsync();
        var list = await ListAsync();
        engines.ClipText = " ";

        await list.TranscribeAgainCommand.ExecuteAsync(list.Rows[0]);

        list.Rows[0].Status.ShouldBe("No words were heard in it");
        RecordingNote.Read(markdown)!.NoWords.ShouldBeTrue();
        File.Exists(Path.ChangeExtension(markdown, ".raw.md")).ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task It_goes_on_when_the_list_is_closed_and_an_update_waits_for_it()
    {
        var markdown = Record("20261231-100000");
        await OpenAsync();
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9";
        var listWindow = window.ShowRecordings()!;
        var list = await ListAsync();
        engines.ClipGate = new TaskCompletionSource();
        engines.ClipText = "Da.";

        var fetching = list.TranscribeAgainCommand.ExecuteAsync(list.Rows[0]);
        await SettleAsync();
        listWindow.Close();
        list = await ListAsync();
        list.Rows[0].Status.ShouldBe("Transcribing it once more. A long one takes a while.");
        list.Rows[0].CanTranscribe.ShouldBeFalse();
        list.Rows[0].ShowsActions.ShouldBeTrue();

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        updates.ApplyAttempts.ShouldBe(0);

        engines.ClipGate.SetResult();
        await fetching;
        RawOf(markdown).ShouldBe("Da.");
        list.Rows[0].Status.ShouldBeEmpty();
        viewModel.IsWarning.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Ours_goes_onto_the_page()
    {
        await OpenAsync();
        await LoseTakeAsync();
        var list = await ListAsync();
        var row = list.Rows.ShouldHaveSingleItem();
        row.IsOurs.ShouldBeTrue();
        row.Status.ShouldBe("No text yet");
        row.CanBeMarkedAsDone.ShouldBeFalse();

        engines.ClipText = "Da.";
        await list.TranscribeAgainCommand.ExecuteAsync(row);
        await SettleAsync();
        await list.RefreshAsync();

        window.Text.ShouldBe("Da.");
        row.Status.ShouldBe("This window");
        row.OffersTranscribing.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task What_another_window_has_open_cannot_be_touched()
    {
        await OpenAsync();
        await LoseTakeAsync();
        var theirs = viewModel.DocumentPath;
        await OpenAsync();

        var list = await ListAsync();
        var row = list.Rows.Single(r => r.Recording.MarkdownPath == theirs);
        row.Status.ShouldBe("Open in another window");
        list.Selected = row;
        row.ShowsActions.ShouldBeFalse();
        (await viewModel.FetchAsync(theirs)).ShouldBe("Another mumblr window has it open.");
        engines.Clips.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task Marked_as_done_it_is_quiet_and_can_still_be_fetched()
    {
        var markdown = Record("20261231-100000");
        await OpenAsync();
        var list = await ListAsync();
        var row = list.Rows[0];

        await list.MarkAsDoneCommand.ExecuteAsync(row);
        row.Status.ShouldBe("No text, marked as done");
        row.NeedsSomebody.ShouldBeFalse();
        row.ShowsActions.ShouldBeFalse();
        list.Summary.ShouldBe("1 recording");

        list.Selected = row;
        row.ShowsActions.ShouldBeTrue();
        row.CanBeMarkedAsDone.ShouldBeFalse();
        engines.ClipText = "Doch noch.";
        await list.TranscribeAgainCommand.ExecuteAsync(row);
        RawOf(markdown).ShouldBe("Doch noch.");
        RecordingNote.Read(markdown).ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task Marked_as_done_it_still_knows_which_part_it_was()
    {
        var markdown = Record("20261231-100000", "Der Anfang.", seconds: 3);
        new RecordingNote { Missing = [new MissingStretch(32000, 64000, null)] }.Save(markdown);
        await OpenAsync();
        var list = await ListAsync();

        await list.MarkAsDoneCommand.ExecuteAsync(list.Rows[0]);
        list.Rows[0].Status.ShouldBe("Part of the text is missing, marked as done");
        await list.TranscribeAgainCommand.ExecuteAsync(list.Rows[0]);

        engines.Clips.ShouldHaveSingleItem().Length.ShouldBe(32000);
    }

    // ---------------------------------------------------------------- what else one does with it

    [AvaloniaFact]
    public async Task Its_text_can_be_copied_or_put_on_the_page()
    {
        Record("20261231-100000", "Von gestern.");
        await OpenAsync();
        window.Text = "Von heute.\n";
        var list = await ListAsync();

        await list.PutOnPageCommand.ExecuteAsync(list.Rows[0]);
        window.Text.ShouldBe("Von heute.\n\nVon gestern.");
        list.Footer.ShouldBe("It is at the end of the page.");
        viewModel.RevertLastCommandCommand.Execute(null);
        window.Text.ShouldBe("Von heute.\n");

        await list.CopyCommand.ExecuteAsync(list.Rows[0]);
        (await TopLevel.GetTopLevel(window)!.Clipboard!.TryGetDataAsync())!.TryGetTextAsync().Result.ShouldBe("Input from STT:\n\nVon gestern.");

        await PressRecordAsync();
        await list.PutOnPageCommand.ExecuteAsync(list.Rows[0]);
        window.Text.ShouldBe("Von heute.\n");
        list.Footer.ShouldStartWith("Not while you are recording");
    }

    [AvaloniaFact]
    public async Task Ours_is_played_from_a_copy_because_the_window_holds_it()
    {
        var other = Record("20261231-100000", "Da.");
        await OpenAsync();
        await LoseTakeAsync();
        var list = await ListAsync();

        await list.PlayCommand.ExecuteAsync(list.Rows[1]);
        played.ShouldBe([Path.ChangeExtension(other, ".wav")]);

        await list.PlayCommand.ExecuteAsync(list.Rows[0]);
        played[1].ShouldNotStartWith(workspace);
        File.ReadAllBytes(played[1]).ShouldBe(WavWriter.ToWavBytes([.. Enumerable.Repeat((byte)1, Recording.LeastBytes)]));

        CloseWindow();
        Directory.Exists(Path.GetDirectoryName(played[1])).ShouldBeFalse();
    }

    // ---------------------------------------------------------------- the start

    [AvaloniaTheory]
    [InlineData(1, "A recording in this folder has no text yet. See Recordings in the ... menu.")]
    [InlineData(2, "2 recordings in this folder have no text yet. See Recordings in the ... menu.")]
    public async Task A_start_says_once_that_something_is_missing(int count, string message)
    {
        for (var i = 0; i < count; i++)
            new RecordingNote { Missing = [new MissingStretch(0, null, null)] }.Save(Record($"20261231-10000{i}"));

        await OpenAsync();

        viewModel.StatusMessage.ShouldBe(message);
        viewModel.IsWarning.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task But_not_over_something_that_keeps_the_window_from_working()
    {
        new RecordingNote { Missing = [new MissingStretch(0, null, null)] }.Save(Record("20261231-100000"));

        await OpenAsync(microphone: null);

        viewModel.StatusMessage.ShouldBe("Pick a microphone to start.");
        viewModel.IsWarning.ShouldBeTrue();
    }

    // ---------------------------------------------------------------- the window

    [AvaloniaFact]
    public async Task The_list_opens_once_follows_what_happens_and_closes_with_escape()
    {
        await OpenAsync();
        var listWindow = window.ShowRecordings()!;
        window.ShowRecordings().ShouldBeSameAs(listWindow);
        var list = (RecordingsViewModel)listWindow.DataContext!;

        // That it has come to the front reads the folder as well, and that is not what is asked here.
        await SettleAsync();
        await list.RefreshAsync();
        list.IsEmpty.ShouldBeTrue();

        await LoseTakeAsync();
        for (var i = 0; i < 100 && list.Rows is not [{ IsMissing: true }]; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            await SettleAsync();
        }

        list.IsEmpty.ShouldBeFalse();
        list.Rows.ShouldHaveSingleItem().Status.ShouldBe("No text yet");

        listWindow.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await SettleAsync();
        listWindow.IsVisible.ShouldBeFalse();
        window.ShowRecordings().ShouldNotBeSameAs(listWindow);
    }

    [AvaloniaFact]
    public async Task A_row_stays_the_same_one_when_the_folder_is_read_again()
    {
        Record("20261231-100000", "Eins.");
        Record("20261231-110000", "Zwei.");
        await OpenAsync();
        var list = await ListAsync();
        var chosen = list.Selected = list.Rows[1];

        // Nothing new, so nothing moves under the pointer.
        var changes = 0;
        list.Rows.CollectionChanged += (_, _) => changes++;
        await list.RefreshAsync();
        changes.ShouldBe(0);

        Record("20261231-120000", "Drei.");
        await list.RefreshAsync();
        list.Rows.Count.ShouldBe(3);
        list.Selected.ShouldBeSameAs(chosen);
        chosen.IsSelected.ShouldBeTrue();

        foreach (var file in Directory.GetFiles(workspace, "dictated-20261231-100000*"))
        {
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }

        await list.RefreshAsync();
        list.Rows.Count.ShouldBe(2);
        list.Selected.ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task Hundreds_of_recordings_are_not_all_drawn()
    {
        for (var i = 0; i < 400; i++)
            Record($"20260101-{i / 60:00}{i % 60:00}00", $"Nummer {i}.");
        await OpenAsync();

        var listWindow = window.ShowRecordings()!;
        await ((RecordingsViewModel)listWindow.DataContext!).RefreshAsync();
        await SettleAsync();
        listWindow.UpdateLayout();

        listWindow.GetVisualDescendants().OfType<ListBoxItem>().Count().ShouldBeInRange(3, 60);
    }

    [AvaloniaFact]
    public async Task Nothing_is_cut_off_at_the_narrowest()
    {
        var part = Record("20261231-100000", string.Join(' ', Enumerable.Repeat("Donaudampfschifffahrtsgesellschaft", 20)), seconds: 4000);
        new RecordingNote { Missing = [new MissingStretch(0, 32000, null)] }.Save(part);
        await OpenAsync();
        var listWindow = window.ShowRecordings()!;
        listWindow.Width = 400;
        var list = (RecordingsViewModel)listWindow.DataContext!;
        await list.RefreshAsync();
        list.Rows[0].Problem = "Your ElevenLabs credits are used up, and the next ones come at the beginning of the next month";
        await SettleAsync();
        listWindow.UpdateLayout();
        Buttons().Select(b => b.Content).ShouldBe(["Transcribe again", "Play", "Mark as done"]);

        list.Selected = list.Rows[0];
        await SettleAsync();
        listWindow.UpdateLayout();
        List<Button> Buttons() => [.. listWindow.GetVisualDescendants().OfType<ListBoxItem>().Single().GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)];
        var buttons = Buttons();
        buttons.Select(b => b.Content).ShouldBe(["Transcribe again", "Play", "Copy", "Put on the page", "Mark as done"]);
        foreach (var control in buttons.Concat<Control>(listWindow.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)))
        {
            var place = new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(listWindow)!.Value);
            place.Left.ShouldBeGreaterThanOrEqualTo(0);
            place.Right.ShouldBeLessThanOrEqualTo(listWindow.Bounds.Width, control.ToString());
        }
    }

    [Theory]
    [InlineData("2027-01-01T08:00", "Today")]
    [InlineData("2026-12-31T23:59", "Yesterday")]
    [InlineData("2026-12-30T23:59", "30 Dec 2026")]
    public void The_day_is_said_the_way_people_do(string day, string said) =>
        RecordingRow.Day(DateTime.Parse(day), new DateTime(2027, 1, 1, 12, 0, 0)).ShouldBe(said);

    [Fact]
    public void And_within_the_year_without_it() =>
        RecordingRow.Day(new DateTime(2027, 1, 4), new DateTime(2027, 3, 1)).ShouldBe("Mon 4 Jan");

    public void Dispose()
    {
        foreach (var (w, vm) in open)
        {
            vm.Shutdown();
            w.Close();
        }

        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, null);
        foreach (var file in Directory.EnumerateFiles(workspace, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(workspace, recursive: true);
    }
}
