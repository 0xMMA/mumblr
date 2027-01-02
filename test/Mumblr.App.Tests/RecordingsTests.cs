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

    private async Task OpenAsync(SttMode mode = SttMode.Realtime, string? microphone = "dev-1", Action? atOnce = null)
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
        atOnce?.Invoke();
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

        RecordingNote.Read(viewModel.DocumentPath)!.Missing.ShouldHaveSingleItem().Reason.ShouldBe("mumblr was closed before the text was there");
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
        _ = Task.Run(() =>
        {
            meanwhile = RecordingNote.Read(markdown);
            engines.Last.StopGate.SetResult();
        }, TestContext.Current.CancellationToken);

        CloseWindow();

        meanwhile!.Missing.ShouldBe([new MissingStretch(0, null, "mumblr was closed before the text was there")]);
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
    public async Task A_window_that_could_not_wait_any_longer_notes_it()
    {
        await OpenAsync();
        await PressRecordAsync();
        Say(1);
        engines.Last!.StopGate = new TaskCompletionSource();
        viewModel.WaitsAtClosing = TimeSpan.FromMilliseconds(50);

        CloseWindow();

        RecordingNote.Read(viewModel.DocumentPath)!.Missing.ShouldBe([new MissingStretch(0, Recording.LeastBytes, "mumblr was closed before the text was there")]);
    }

    [AvaloniaTheory]
    [InlineData("silent")]
    [InlineData("good")]
    [InlineData("lost")]
    public async Task A_crash_in_a_later_take_does_not_go_unnoticed(string first)
    {
        // Nothing runs after a crash, so the files have to say it while it is still going well.
        await OpenAsync(SttMode.Batch);
        if (first == "lost")
        {
            await PressRecordAsync();
            Say(1);
            engines.Last!.FailureRaisedOnStop = new InvalidOperationException("Weg");
            await PressRecordAsync();
        }
        else
        {
            await PressRecordAsync();
            Say(1);
            engines.Last!.TextOnStop = first == "good" ? "Der erste." : null;
            await PressRecordAsync();
            Recording.Read(viewModel.DocumentPath, viewModel.DocumentPath)!.IsMissing.ShouldBeFalse();
        }

        await PressRecordAsync();
        Say(2);

        var found = Recording.Read(viewModel.DocumentPath, viewModel.DocumentPath)!;
        found.IsMissing.ShouldBeTrue();
        found.Missing[^1].ShouldBe(new MissingStretch(Recording.LeastBytes, null, "mumblr was closed before the text was there"));
        found.Missing.Count.ShouldBe(first == "lost" ? 2 : 1);
    }

    [AvaloniaFact]
    public async Task A_take_that_goes_on_after_a_command_is_noted_from_there()
    {
        await OpenAsync();
        await PressRecordAsync();
        Say(1);
        engines.Last!.Commit("Der Anfang.");
        await SettleAsync();

        viewModel.Composer.Text = "shorter";
        await viewModel.Composer.SubmitCommand.ExecuteAsync(null);
        for (var i = 0; i < 100 && engines.Created.Count < 2; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            await SettleAsync();
        }

        await SettleAsync();
        viewModel.IsRecording.ShouldBeTrue();
        RecordingNote.Read(viewModel.DocumentPath)!.Missing.ShouldHaveSingleItem().From.ShouldBe(Recording.LeastBytes);

        await PressRecordAsync();
        RecordingNote.Read(viewModel.DocumentPath).ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task A_note_that_would_not_go_when_the_take_ended_goes_with_the_window()
    {
        await OpenAsync();
        await PressRecordAsync();
        Say(1);
        engines.Last!.TextOnStop = "Alles da.";
        var note = RecordingNote.PathFor(viewModel.DocumentPath);
        var held = File.ReadAllText(note);
        File.Delete(note);
        Directory.CreateDirectory(note);
        await PressRecordAsync();
        Directory.Delete(note);
        File.WriteAllText(note, held);

        CloseWindow();

        RawOf(viewModel.DocumentPath).ShouldBe("Alles da.");
        File.Exists(note).ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Words_the_disk_did_not_take_are_not_silence()
    {
        await OpenAsync();
        await PressRecordAsync();
        Say(1);
        var raw = Path.ChangeExtension(viewModel.DocumentPath, ".raw.md");
        Directory.CreateDirectory(raw);
        engines.Last!.Commit("Nur auf der Seite.");
        await SettleAsync();
        await PressRecordAsync();
        Directory.Delete(raw);

        window.Text.ShouldBe("Nur auf der Seite.");
        RecordingNote.Read(viewModel.DocumentPath)!.Missing.ShouldBe([new MissingStretch(0, Recording.LeastBytes, "The text could not be written to the disk")]);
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
        viewModel.StatusMessage.ShouldNotContain("missing");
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
    public async Task One_whose_text_could_not_be_written_is_not_forgotten_over_the_next()
    {
        // It was paid for, and would have been gone without a word.
        var markdown = Record("20261231-100000", seconds: 3);
        var raw = Path.ChangeExtension(markdown, ".raw.md");
        var (first, second) = (new MissingStretch(0, 32000, null), new MissingStretch(64000, null, null));
        new RecordingNote { Missing = [first, second] }.Save(markdown);
        await OpenAsync();
        var list = await ListAsync();
        var calls = 0;
        engines.ClipAnswer = _ =>
        {
            if (++calls == 1)
            {
                Directory.CreateDirectory(raw);
                return "Der Anfang.";
            }

            Directory.Delete(raw);
            return "Das Ende.";
        };

        await list.TranscribeAgainCommand.ExecuteAsync(list.Rows[0]);

        RawOf(markdown).ShouldBe("Das Ende.");
        RecordingNote.Read(markdown)!.Missing.ShouldBe([first]);
        list.Rows[0].Status.ShouldStartWith("It did not work yet.");
        list.Rows[0].NeedsSomebody.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_note_that_could_not_be_saved_is_saved_with_the_next_chance()
    {
        // Or what has come is offered again, and paid for twice.
        var markdown = Record("20261231-100000", seconds: 3);
        var note = RecordingNote.PathFor(markdown);
        var second = new MissingStretch(64000, null, null);
        new RecordingNote { Missing = [new MissingStretch(0, 32000, null), second] }.Save(markdown);
        await OpenAsync();
        var list = await ListAsync();
        var calls = 0;
        engines.ClipAnswer = _ =>
        {
            if (++calls == 1)
            {
                // Nothing can be written beside it under this name.
                Directory.CreateDirectory(note + ".tmp");
                return "Der Anfang.";
            }

            Directory.Delete(note + ".tmp");
            throw new InvalidOperationException("Kein Netz");
        };

        await list.TranscribeAgainCommand.ExecuteAsync(list.Rows[0]);

        RawOf(markdown).ShouldBe("Der Anfang.");
        RecordingNote.Read(markdown)!.Missing.ShouldBe([second]);
        list.Rows[0].Status.ShouldBe("It did not work yet. Kein Netz.");
    }

    [AvaloniaFact]
    public async Task And_if_it_never_can_somebody_is_told_before_they_pay_again()
    {
        var markdown = Record("20261231-100000", seconds: 3);
        new RecordingNote { Missing = [new MissingStretch(0, 32000, null), new MissingStretch(64000, null, null)] }.Save(markdown);
        await OpenAsync();
        var list = await ListAsync();
        engines.ClipAnswer = _ =>
        {
            Directory.CreateDirectory(RecordingNote.PathFor(markdown) + ".tmp");
            return engines.Clips.Count == 1 ? "Der Anfang." : throw new InvalidOperationException("Kein Netz");
        };

        await list.TranscribeAgainCommand.ExecuteAsync(list.Rows[0]);

        list.Rows[0].Status.ShouldStartWith("The text is in the .raw.md, but the note about it could not be saved");
        Directory.Delete(RecordingNote.PathFor(markdown) + ".tmp");
    }

    [AvaloniaFact]
    public async Task Another_window_was_faster()
    {
        var markdown = Record("20261231-100000");
        await OpenAsync();
        var list = await ListAsync();
        var row = list.Rows[0];
        engines.ClipFailure = new InvalidOperationException("Your ElevenLabs credits are used up");
        await list.TranscribeAgainCommand.ExecuteAsync(row);
        row.Status.ShouldBe("It did not work yet. Your ElevenLabs credits are used up.");
        row.Name.ShouldEndWith("credits are used up");

        // Over there, and nobody has told this list.
        RawFile.Append(Path.ChangeExtension(markdown, ".raw.md"), "Von nebenan.");
        engines.Clips.Clear();
        await list.TranscribeAgainCommand.ExecuteAsync(row);

        engines.Clips.ShouldBeEmpty();
        row.Status.ShouldBeEmpty();
        list.Notice.ShouldBeEmpty("nothing was listened to, so nothing was silent");
    }

    [AvaloniaFact]
    public async Task An_old_complaint_goes_when_the_text_is_there()
    {
        var markdown = Record("20261231-100000");
        await OpenAsync();
        var list = await ListAsync();
        engines.ClipFailure = new InvalidOperationException("Your ElevenLabs credits are used up");
        await list.TranscribeAgainCommand.ExecuteAsync(list.Rows[0]);

        RawFile.Append(Path.ChangeExtension(markdown, ".raw.md"), "Von nebenan.");
        await list.RefreshAsync();

        list.Rows[0].Status.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task They_go_one_after_the_other()
    {
        Record("20261231-100000");
        Record("20261231-110000");
        await OpenAsync();
        var list = await ListAsync();
        engines.ClipGate = new TaskCompletionSource();
        engines.ClipText = "Da.";

        var both = Task.WhenAll(list.TranscribeAgainCommand.ExecuteAsync(list.Rows[0]), list.TranscribeAgainCommand.ExecuteAsync(list.Rows[1]));
        for (var i = 0; i < 100 && engines.Clips.Count == 0; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            await SettleAsync();
        }

        list.Rows[0].Status.ShouldStartWith("Transcribing it once more.");
        list.Rows[1].Status.ShouldBe("Waits for the one before it.");
        engines.Clips.Count.ShouldBe(1);

        engines.ClipGate.SetResult();
        await both;
        engines.Clips.Count.ShouldBe(2);
        list.Rows.ShouldAllBe(row => row.Status == string.Empty);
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
        list.Footer.ShouldBe("No words were heard in what was missing.");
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
    public async Task A_take_that_is_running_is_not_missing()
    {
        await OpenAsync();
        await PressRecordAsync();
        Say(1);
        var list = await ListAsync();

        var row = list.Rows.ShouldHaveSingleItem();
        row.Status.ShouldBe("Recording now");
        row.NeedsSomebody.ShouldBeFalse();
        list.Summary.ShouldBe("1 recording");
    }

    [AvaloniaFact]
    public async Task What_is_fetched_in_the_window_shows_in_the_open_list()
    {
        await OpenAsync();
        await LoseTakeAsync();
        window.ShowRecordings();
        var list = await ListAsync();
        await SettleAsync();
        await list.RefreshAsync();
        list.Rows[0].Status.ShouldBe("No text yet");

        engines.ClipText = "Da.";
        await viewModel.TranscribeAgainCommand.ExecuteAsync(null);
        for (var i = 0; i < 100 && list.Rows[0].Status != "This window"; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            await SettleAsync();
        }

        list.Rows[0].Status.ShouldBe("This window");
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
        (await viewModel.FetchAsync(theirs)).Problem.ShouldBe("Another mumblr window has it open.");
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

        engines.ClipFailure = new InvalidOperationException("Kein Netz");
        await list.TranscribeAgainCommand.ExecuteAsync(list.Rows[0]);
        engines.Clips.ShouldHaveSingleItem().Length.ShouldBe(32000);
        list.Rows[0].Status.ShouldBe("It did not work yet. Kein Netz.");
        list.Rows[0].NeedsSomebody.ShouldBeFalse("that it did not work makes it no less done");
    }

    [AvaloniaFact]
    public async Task It_stays_done_when_only_a_part_of_it_came()
    {
        var markdown = Record("20261231-100000", "Der Anfang.", seconds: 3);
        new RecordingNote { Missing = [new MissingStretch(0, 32000, null), new MissingStretch(64000, null, null)], Done = true }.Save(markdown);
        await OpenAsync();
        var list = await ListAsync();
        var calls = 0;
        engines.ClipAnswer = _ => ++calls == 1 ? "Die Mitte." : throw new InvalidOperationException("Kein Netz");

        await list.TranscribeAgainCommand.ExecuteAsync(list.Rows[0]);

        var note = RecordingNote.Read(markdown)!;
        note.Missing.Count.ShouldBe(1);
        note.Done.ShouldBeTrue();
        list.Rows[0].NeedsSomebody.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task What_is_being_fetched_over_there_is_not_marked_as_done_here()
    {
        var markdown = Record("20261231-100000");
        await OpenAsync();
        var list = await ListAsync();

        using (DictationClaim.TryTake(markdown))
            await list.MarkAsDoneCommand.ExecuteAsync(list.Rows[0]);

        RecordingNote.Read(markdown).ShouldBeNull();
        list.Notice.ShouldBe("Another mumblr window has it open.");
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
    [InlineData(1, "Text is missing from a recording in this folder. See Recordings in the ... menu.")]
    [InlineData(2, "Text is missing from 2 recordings in this folder. See Recordings in the ... menu.")]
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

    [AvaloniaFact]
    public async Task And_not_to_somebody_who_is_talking_already()
    {
        new RecordingNote { Missing = [new MissingStretch(0, null, null)] }.Save(Record("20261231-100000"));

        await OpenAsync(atOnce: () => _ = viewModel.ToggleRecordingCommand.ExecuteAsync(null));

        viewModel.IsRecording.ShouldBeTrue();
        viewModel.StatusMessage.ShouldNotContain("missing");
    }

    // ---------------------------------------------------------------- the window

    [AvaloniaFact]
    public async Task The_keyboard_gets_to_every_button_and_a_row_has_a_name()
    {
        Record("20261231-100000");
        await OpenAsync();
        var listWindow = window.ShowRecordings()!;
        var list = (RecordingsViewModel)listWindow.DataContext!;
        await list.RefreshAsync();
        await SettleAsync();
        listWindow.UpdateLayout();
        var item = listWindow.GetVisualDescendants().OfType<ListBoxItem>().Single();

        Avalonia.Automation.AutomationProperties.GetName(item).ShouldBe($"{list.Rows[0].When}, 0:01. No text yet");

        item.Focus();
        var reached = new List<object?>();
        for (var i = 0; i < 5; i++)
        {
            listWindow.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            reached.Add((listWindow.FocusManager!.GetFocusedElement() as Button)?.Content);
        }

        reached.ShouldBe(["Transcribe again", "Play", "Mark as done", "Clean up", "Open folder"]);
    }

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
        buttons.Select(b => b.Content).ShouldBe(["Transcribe again", "Play", "Copy", "Put on the page", "Mark as done", "Delete"]);
        NothingSticksOut(listWindow);
    }

    private static void NothingSticksOut(Window of)
    {
        foreach (var control in of.GetVisualDescendants().OfType<Control>().Where(c => c is TextBlock or Button or RadioButton && c.IsEffectivelyVisible))
        {
            var place = new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(of)!.Value);
            place.Left.ShouldBeGreaterThanOrEqualTo(0);
            place.Right.ShouldBeLessThanOrEqualTo(of.Bounds.Width, control.ToString());
            place.Bottom.ShouldBeLessThanOrEqualTo(of.Bounds.Height, control.ToString());
        }
    }

    // ---------------------------------------------------------------- tidying up

    private readonly List<string> recycled = [];

    private async Task<RecordingsViewModel> TidyListAsync()
    {
        await OpenAsync();
        var list = await ListAsync();
        list.Recycle = paths =>
        {
            foreach (var path in paths)
            {
                recycled.Add(Path.GetFileName(path));
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        };
        return list;
    }

    /// <summary>As if nobody had touched it since.</summary>
    private string Age(string markdown, int days)
    {
        foreach (var file in Directory.GetFiles(workspace, Path.GetFileNameWithoutExtension(markdown) + ".*"))
        {
            var attributes = File.GetAttributes(file);
            File.SetAttributes(file, FileAttributes.Normal);
            File.SetLastWriteTime(file, DateTime.Now.AddDays(-days));
            File.SetAttributes(file, attributes);
        }

        return markdown;
    }

    [AvaloniaFact]
    public async Task One_is_deleted_with_all_that_belongs_to_it()
    {
        Record("20261230-100000", "Bleibt.");
        Record("20261231-100000", "Geht.");
        var list = await TidyListAsync();
        var row = list.Rows[0];
        row.CanBeDeleted.ShouldBeFalse("one slip away from Play");
        list.Selected = row;
        row.CanBeDeleted.ShouldBeTrue();

        await list.DeleteCommand.ExecuteAsync(row);

        recycled.ShouldBe(["dictated-20261231-100000.wav", "dictated-20261231-100000.raw.md"]);
        list.Rows.ShouldHaveSingleItem().Beginning.ShouldBe("Bleibt.");
        list.Footer.ShouldBe("1 recording moved to the recycle bin.");
        list.Selected.ShouldBeNull("a second click would take the next one");
    }

    [AvaloniaFact]
    public async Task Ours_cannot_be_deleted()
    {
        var list = await TidyListAsync();
        await PressRecordAsync();
        Say(1);
        await PressRecordAsync();
        await list.RefreshAsync();
        var row = list.Selected = list.Rows.ShouldHaveSingleItem();
        row.IsOurs.ShouldBeTrue();
        row.CanBeDeleted.ShouldBeFalse();

        await list.DeleteCommand.ExecuteAsync(row);
        await list.OpenTidyUpCommand.ExecuteAsync(null);
        list.TakesEverything = true;
        list.FullAmount.ShouldBe("None");
        list.TidyUpCommand.CanExecute(null).ShouldBeFalse();
        recycled.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task The_old_ones_go_and_what_has_no_text_yet_stays()
    {
        Age(Record("20200101-100000", "Alt."), 8);
        Age(Record("20200102-100000"), 8);
        Age(Record("20200103-100000", "Alt, aber vor kurzem noch benutzt."), 6);
        Record("20261231-100000", "Neu.");
        var empty = Path.Combine(workspace, "dictated-20200104-100000.md");
        File.WriteAllText(empty, string.Empty);
        Age(empty, 8);
        var list = await TidyListAsync();

        await list.OpenTidyUpCommand.ExecuteAsync(null);
        list.IsTidyingUp.ShouldBeTrue();
        list.TakesOld.ShouldBeTrue("the one that takes less");
        list.OldAmount.ShouldBe("1 recording, 32 KB");
        list.MissingWarning.ShouldBeEmpty();
        list.WhatGoes.ShouldBe(
            "1 recording whose text is missing stays. 1 empty file from windows where nothing was said goes too. "
            + "Audio, text and page go to the recycle bin. What is open in a window stays, and so does a page that was only typed.");

        await list.TidyUpCommand.ExecuteAsync(null);

        recycled.ShouldBe(["dictated-20200101-100000.wav", "dictated-20200101-100000.raw.md", "dictated-20200104-100000.md"], ignoreOrder: true);
        list.IsTidyingUp.ShouldBeFalse();
        list.Rows.Count.ShouldBe(3);
        list.Footer.ShouldBe("1 recording moved to the recycle bin.");
    }

    [AvaloniaFact]
    public async Task Everything_says_first_that_text_is_missing()
    {
        Record("20261230-100000");
        new RecordingNote { Done = true }.Save(Record("20261230-110000"));
        Record("20261231-100000", "Neu.");
        var list = await TidyListAsync();
        await list.OpenTidyUpCommand.ExecuteAsync(null);
        list.OldAmount.ShouldBe("None");
        list.TidyUpCommand.CanExecute(null).ShouldBeFalse();

        list.TakesEverything = true;
        list.FullAmount.ShouldBe("3 recordings, 96 KB");
        list.MissingWarning.ShouldBe("Text is missing from one of them. You can still transcribe it.");
        list.TidyUpCommand.CanExecute(null).ShouldBeTrue();

        // What has come since was not counted, and nobody has said yes to it.
        Record("20261231-110000", "Gerade erst.");
        await list.TidyUpCommand.ExecuteAsync(null);
        list.Rows.ShouldHaveSingleItem().Beginning.ShouldBe("Gerade erst.");

        // And the next time it starts with the old ones again.
        await list.OpenTidyUpCommand.ExecuteAsync(null);
        list.TakesOld.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task What_stays_is_said_and_so_is_what_the_recycle_bin_does_not_take()
    {
        var played = Record("20261230-100000", "Wird gerade abgespielt.");
        Record("20261231-100000", "Geht.");
        var list = await TidyListAsync();
        await list.OpenTidyUpCommand.ExecuteAsync(null);
        list.TakesEverything = true;
        using (new FileStream(Path.ChangeExtension(played, ".wav"), FileMode.Open, FileAccess.Read, FileShare.Read))
            await list.TidyUpCommand.ExecuteAsync(null);
        list.Footer.ShouldBe("1 recording moved to the recycle bin. 1 recording stayed, because it is in use.");

        list.Recycle = _ => throw new IOException("The recycle bin does not take it.");
        await list.DeleteCommand.ExecuteAsync(list.Rows.ShouldHaveSingleItem());
        list.Footer.ShouldBe("That did not work. The recycle bin does not take it.");
        list.Rows.ShouldHaveSingleItem();
    }

    [AvaloniaFact]
    public async Task What_had_gone_before_it_stopped_is_said_too()
    {
        Record("20261230-100000", "Eins.");
        Record("20261231-100000", "Zwei.");
        var list = await TidyListAsync();
        await list.OpenTidyUpCommand.ExecuteAsync(null);
        list.TakesEverything = true;
        list.Recycle = paths =>
        {
            foreach (var path in paths.Take(2))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }

            throw new IOException("A file could not be moved.");
        };

        await list.TidyUpCommand.ExecuteAsync(null);
        list.Footer.ShouldBe("1 recording moved to the recycle bin, then it stopped. A file could not be moved.");
        list.Rows.ShouldHaveSingleItem();
    }

    [AvaloniaFact]
    public async Task While_it_goes_nothing_can_be_touched_and_an_update_waits()
    {
        Record("20261230-100000", "Bleibt.");
        Record("20261231-100000", "Geht.");
        var list = await TidyListAsync();
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9";
        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        var listWindow = window.ShowRecordings()!;
        await SettleAsync();
        await list.RefreshAsync();
        await SettleAsync();
        listWindow.UpdateLayout();
        list.Selected = list.Rows[0];
        await SettleAsync();
        listWindow.GetVisualDescendants().OfType<Button>().Single(b => b is { Content: "Delete", IsEffectivelyVisible: true }).Focus(NavigationMethod.Tab);

        var recycle = list.Recycle;
        using var gate = new ManualResetEventSlim();
        list.Recycle = paths =>
        {
            gate.Wait(TestContext.Current.CancellationToken);
            recycle(paths);
        };
        var deleting = list.DeleteCommand.ExecuteAsync(list.Rows[0]);
        for (var i = 0; i < 100 && !list.IsPuttingAway; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            await SettleAsync();
        }

        list.Footer.ShouldBe("Moving to the recycle bin");
        listWindow.FindControl<ListBox>("List")!.IsEffectivelyEnabled.ShouldBeFalse();

        // It would find them held, and call them open in another window.
        await list.RefreshAsync();
        list.Rows.ShouldAllBe(row => row.Status == "");

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        updates.ApplyAttempts.ShouldBe(0);
        viewModel.StatusMessage.ShouldBe("Recordings are being moved to the recycle bin. Update when that is done.");

        gate.Set();
        await deleting;
        await SettleAsync();
        viewModel.IsWarning.ShouldBeFalse();
        list.Rows.ShouldHaveSingleItem().Beginning.ShouldBe("Bleibt.");
        listWindow.FindControl<ListBox>("List")!.IsEffectivelyEnabled.ShouldBeTrue();
        var focused = listWindow.FocusManager!.GetFocusedElement().ShouldBeOfType<ListBoxItem>("the next one is where the last one was");
        focused.Classes.ShouldContain(":focus-visible");
        list.Selected.ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task Whoever_types_on_the_page_again_is_not_taken_away_from_it()
    {
        Record("20261231-100000", "Geht.");
        var list = await TidyListAsync();
        var listWindow = window.ShowRecordings()!;
        await SettleAsync();
        list.Selected = list.Rows[0];
        var page = window.GetVisualDescendants().OfType<AvaloniaEdit.Editing.TextArea>().First();
        var recycle = list.Recycle;
        list.Recycle = paths =>
        {
            Dispatcher.UIThread.Invoke(() => page.Focus());
            recycle(paths);
        };

        var deleting = list.DeleteCommand.ExecuteAsync(list.Rows[0]);
        for (var i = 0; i < 200 && !deleting.IsCompleted; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            await SettleAsync();
        }

        await deleting;
        await SettleAsync();
        listWindow.IsVisible.ShouldBeTrue();
        list.Rows.ShouldBeEmpty();
        page.IsFocused.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task In_a_long_list_the_keyboard_keeps_its_place_too()
    {
        for (var i = 0; i < 60; i++)
            Record($"20261231-10{i:00}00", $"Nummer {i}.");
        var list = await TidyListAsync();
        var listWindow = window.ShowRecordings()!;
        await SettleAsync();
        listWindow.UpdateLayout();
        list.Selected = list.Rows[40];

        await list.DeleteCommand.ExecuteAsync(list.Rows[40]);
        await SettleAsync();
        await SettleAsync();
        listWindow.FocusManager!.GetFocusedElement().ShouldBeOfType<ListBoxItem>().DataContext.ShouldBeSameAs(list.Rows[40]);
    }

    [AvaloniaFact]
    public async Task What_is_recorded_while_it_goes_is_in_the_list_afterwards()
    {
        Record("20261230-100000", "Geht.");
        var list = await TidyListAsync();
        var recycle = list.Recycle;
        list.Recycle = paths =>
        {
            recycle(paths);

            // After the folder was read for the last time, and before the list is let go.
            System.ComponentModel.PropertyChangedEventHandler? late = null;
            late = (_, e) =>
            {
                if (e.PropertyName != nameof(list.Summary))
                    return;

                list.PropertyChanged -= late;
                Record("20261231-100000", "Neu.");
                _ = list.RefreshAsync();
            };
            list.PropertyChanged += late;
        };

        await list.DeleteCommand.ExecuteAsync(list.Rows[0]);
        list.Rows.ShouldHaveSingleItem().Beginning.ShouldBe("Neu.");
        list.Footer.ShouldBe("1 recording moved to the recycle bin.");
    }

    [AvaloniaFact]
    public async Task What_comes_while_the_choice_is_open_is_counted()
    {
        Record("20261230-100000", "Eins.");
        var list = await TidyListAsync();
        await list.OpenTidyUpCommand.ExecuteAsync(null);
        list.FullAmount.ShouldBe("1 recording, 32 KB");

        Record("20261231-100000", "Zwei.");
        await list.RefreshAsync();
        list.FullAmount.ShouldBe("2 recordings, 64 KB");
    }

    [AvaloniaFact]
    public async Task One_that_is_being_transcribed_cannot_be_deleted()
    {
        Record("20261231-100000");
        var list = await TidyListAsync();
        engines.ClipGate = new TaskCompletionSource();
        var row = list.Selected = list.Rows[0];
        row.CanBeDeleted.ShouldBeTrue();

        var fetching = list.TranscribeAgainCommand.ExecuteAsync(row);
        await SettleAsync();
        row.CanBeDeleted.ShouldBeFalse();
        await list.OpenTidyUpCommand.ExecuteAsync(null);
        list.FullAmount.ShouldBe("None");

        engines.ClipGate.SetResult();
        await fetching;
    }

    [AvaloniaFact]
    public async Task Escape_closes_the_choice_first_and_the_keyboard_stays_where_it_was()
    {
        for (var i = 0; i < 12; i++)
            Record($"20261231-1000{i:00}", i % 2 == 0 ? null : "Gesagt.");
        File.WriteAllText(Path.Combine(workspace, "dictated-20261231-090000.md"), string.Empty);
        await OpenAsync();
        var listWindow = window.ShowRecordings()!;
        (listWindow.Width, listWindow.Height) = (400, 360);
        var list = (RecordingsViewModel)listWindow.DataContext!;
        await list.RefreshAsync();

        await list.OpenTidyUpCommand.ExecuteAsync(null);
        await SettleAsync();
        var choices = listWindow.GetVisualDescendants().OfType<RadioButton>().ToList();
        listWindow.FocusManager!.GetFocusedElement().ShouldBeSameAs(choices[0]);

        choices[1].IsChecked = true;
        await SettleAsync();
        list.TakesEverything.ShouldBeTrue();
        choices[0].IsChecked.ShouldBe(false);
        listWindow.UpdateLayout();
        NothingSticksOut(listWindow);

        listWindow.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await SettleAsync();
        listWindow.IsVisible.ShouldBeTrue();
        list.IsTidyingUp.ShouldBeFalse();
        (listWindow.FocusManager!.GetFocusedElement() as Button)?.Content.ShouldBe("Clean up");

        // Closed with the choice open, the next one starts without it.
        await list.OpenTidyUpCommand.ExecuteAsync(null);
        listWindow.Close();
        list.IsTidyingUp.ShouldBeFalse();
    }

    [Theory]
    [InlineData(0, "1 KB")]
    [InlineData(999_999, "999 KB")]
    [InlineData(19_200_000, "19 MB")]
    [InlineData(1_240_000_000, "1.2 GB")]
    public void A_size_is_said_in_few_digits(long bytes, string said) => RecordingsViewModel.Size(bytes).ShouldBe(said);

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
