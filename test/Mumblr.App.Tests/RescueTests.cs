using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mumblr.App.ViewModels;
using Mumblr.App.Views;
using Mumblr.Core.Commands;
using Mumblr.Core.Config;
using Mumblr.Core.Stt;

namespace Mumblr.App.Tests;

/// <summary>
/// Ten minutes of dictation and no credits left. What was said is on the disk, it is said so at once, and the
/// text comes from there.
/// </summary>
[Collection(ApiKeyCollection.Name)]
public sealed class RescueTests : IDisposable
{
    private readonly string workspace = Path.Combine(Path.GetTempPath(), $"mumblr-rescue-{Guid.NewGuid():N}");
    private readonly FakeSttEngineFactory engines = new();
    private readonly FakeClaudeRunner claude = new();
    private readonly FakeCapture capture = new();
    private readonly FakeHerdr herdr = new() { Installed = true };
    private readonly List<string> shown = [];
    private MainWindow? window;
    private MainViewModel viewModel = null!;

    public RescueTests()
    {
        Directory.CreateDirectory(workspace);
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, "test-key");
    }

    private async Task OpenAsync(bool zen = false, SttMode mode = SttMode.Realtime)
    {
        var store = new ConfigStore(Path.Combine(workspace, "config.json"));
        var config = store.Load();
        config.MicrophoneDeviceId = "dev-1";
        config.SttMode = mode;
        config.Copy.SpeechToTextNote = false;
        store.Save(config);

        window = new MainWindow();
        viewModel = new MainViewModel(
            workspace, window, store, new FakeDeviceEnumerator(), capture, new FakeHotkeyService(), claude, engines, new FakeUpdateService(),
            skills: new FakeSkills(), fileWatcherFactory: (_, _, _) => new NoWatcher(), herdr: herdr)
        {
            ShowHerdr = _ => true,
            ShowInFolder = path =>
            {
                shown.Add(path);
                return null;
            },
        };
        window.DataContext = viewModel;
        window.Show();
        viewModel.Initialize();
        await viewModel.HerdrSearch;
        viewModel.IsZen = zen;
        await SettleAsync();
    }

    private async Task SettleAsync()
    {
        for (var i = 0; i < 8; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();
        }

        window!.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private async Task PressRecordAsync()
    {
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await SettleAsync();
    }

    private async Task TranscribeAgainAsync()
    {
        await viewModel.TranscribeAgainCommand.ExecuteAsync(null);
        await SettleAsync();
    }

    private async Task SayAsync(byte sound, int packets = 1)
    {
        for (var i = 0; i < packets; i++)
            capture.Emit([.. Enumerable.Repeat(sound, 320)]);
        await SettleAsync();
    }

    private async Task RunOutOfCreditsAsync()
    {
        engines.Last!.Fail(new InvalidOperationException("Your ElevenLabs credits are used up"));
        await SettleAsync();
    }

    /// <summary>A take nobody transcribed.</summary>
    private async Task LoseTakeAsync(byte sound)
    {
        await PressRecordAsync();
        await SayAsync(sound);
        await RunOutOfCreditsAsync();
        await PressRecordAsync();
    }

    private string Wav => Path.ChangeExtension(viewModel.DocumentPath, ".wav");

    private string Raw => File.ReadAllText(Path.ChangeExtension(viewModel.DocumentPath, ".raw.md"));

    [AvaloniaFact]
    public async Task It_says_at_once_that_nothing_is_lost_and_goes_on_recording()
    {
        await OpenAsync();
        await PressRecordAsync();
        await SayAsync(1);
        viewModel.ShowsLoss.ShouldBeFalse();

        await RunOutOfCreditsAsync();

        viewModel.ShowsLoss.ShouldBeTrue();
        viewModel.LossTitle.ShouldBe("Still recording. Your words are safe.");
        viewModel.LossText.ShouldStartWith("Your ElevenLabs credits are used up. Keep talking");
        viewModel.IsRecording.ShouldBeTrue();
        capture.IsCapturing.ShouldBeTrue();
        viewModel.CanTranscribeAgain.ShouldBeFalse();
        window!.FindControl<Border>("LossBar")!.IsEffectivelyVisible.ShouldBeTrue();

        await SayAsync(2, packets: 9);
        await PressRecordAsync();

        viewModel.LossTitle.ShouldBe("Your recording is safe.");
        viewModel.LossText.ShouldBe("Your ElevenLabs credits are used up.");
        viewModel.IsWarning.ShouldBeFalse("one notice is enough");
        viewModel.CanTranscribeAgain.ShouldBeTrue();
        new FileInfo(Wav).Length.ShouldBe(44 + (10 * 320));
    }

    [AvaloniaFact]
    public async Task The_text_is_fetched_from_the_file()
    {
        await OpenAsync(mode: SttMode.Batch);
        await PressRecordAsync();
        await SayAsync(1, packets: 3);
        engines.Last!.FailureOnStop = new HttpRequestException("Your ElevenLabs credits are used up");
        await PressRecordAsync();
        viewModel.ShowsLoss.ShouldBeTrue();

        engines.ClipText = "zehn Minuten clod code";
        await TranscribeAgainAsync();

        engines.Clips.ShouldHaveSingleItem().ShouldBe(Enumerable.Repeat((byte)1, 3 * 320));
        window!.Text.ShouldBe("zehn Minuten Claude Code");
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("zehn Minuten Claude Code");
        Raw.ShouldBe("zehn Minuten Claude Code");
        viewModel.HasLoss.ShouldBeFalse();
        viewModel.ShowsLoss.ShouldBeFalse();
        viewModel.CanRestoreRaw.ShouldBeFalse();

        viewModel.RevertLastCommandCommand.Execute(null);
        window.Text.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task What_had_arrived_is_not_there_twice()
    {
        await OpenAsync();
        window!.Text = "Vorher.";
        await PressRecordAsync();
        await SayAsync(1);
        engines.Last!.Commit("Der Anfang,");
        await RunOutOfCreditsAsync();
        await SayAsync(2);
        await PressRecordAsync();
        window.Text.ShouldBe("Vorher. Der Anfang,");

        engines.ClipText = "Der Anfang und das Ende.";
        await TranscribeAgainAsync();

        engines.Clips.ShouldHaveSingleItem().Length.ShouldBe(640);
        window.Text.ShouldBe("Vorher. Der Anfang und das Ende.");
        Raw.ShouldBe("Der Anfang,\n\nDer Anfang und das Ende.");

        // The original on offer is what was said, and it was said once.
        window.Text = "etwas anderes";
        viewModel.RestoreRawCommand.Execute(null);
        window.Text.ShouldBe("Der Anfang und das Ende.");
    }

    [AvaloniaFact]
    public async Task Several_come_back_in_the_order_they_were_said()
    {
        await OpenAsync();
        await LoseTakeAsync(1);
        await PressRecordAsync();
        await SayAsync(2);
        viewModel.ShowsLoss.ShouldBeFalse("nothing can be done about it during a take that goes well");
        engines.Last!.Commit("Zwei.");
        await PressRecordAsync();
        viewModel.ShowsLoss.ShouldBeTrue();
        await LoseTakeAsync(3);
        viewModel.LossTitle.ShouldBe("Your recordings are safe.");

        engines.ClipTexts.Enqueue("Eins.");
        engines.ClipTexts.Enqueue("Drei.");
        await TranscribeAgainAsync();

        engines.Clips.Select(c => (c.Length, c[0])).ShouldBe([(320, (byte)1), (320, (byte)3)]);
        window!.Text.ShouldBe("Eins. Zwei. Drei.");
    }

    [AvaloniaFact]
    public async Task Two_in_a_row_do_not_change_places()
    {
        await OpenAsync();
        await LoseTakeAsync(1);
        await LoseTakeAsync(2);

        engines.ClipTexts.Enqueue("Eins.");
        engines.ClipTexts.Enqueue("Zwei.");
        await TranscribeAgainAsync();

        window!.Text.ShouldBe("Eins. Zwei.");
        viewModel.CanRestoreRaw.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_failure_that_arrives_late_belongs_to_the_take_it_is_about()
    {
        await OpenAsync(zen: true);
        await PressRecordAsync();
        await SayAsync(1);

        // On its way while the take is stopped and the next one is begun.
        engines.Last!.Fail(new IOException("connection lost"));
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await SettleAsync();
        viewModel.IsRecording.ShouldBeTrue();
        viewModel.HasLoss.ShouldBeTrue();
        viewModel.ShowsLoss.ShouldBeFalse();

        await SayAsync(2);
        engines.Last!.Commit("Das Neue.");
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        herdr.Pasted.ShouldHaveSingleItem().ShouldBe("Das Neue.");

        await TranscribeAgainAsync();
        engines.Clips.ShouldHaveSingleItem().ShouldBe(Enumerable.Repeat((byte)1, 320));
    }

    [AvaloniaFact]
    public async Task Nothing_said_is_nothing_saved_under_a_command_either()
    {
        await OpenAsync();
        await PressRecordAsync();
        await RunOutOfCreditsAsync();
        var claimed = true;
        claude.Behaviour = (_, _) =>
        {
            claimed = viewModel.ShowsLoss;
            return new CommandResult(true, "Nichts.", "{}", TimeSpan.FromSeconds(1));
        };
        viewModel.Composer.Text = "nichts";
        await viewModel.Composer.SubmitCommand.ExecuteAsync(null);

        claimed.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task What_works_the_second_time_is_kept_when_the_next_one_does_not()
    {
        await OpenAsync();
        await LoseTakeAsync(1);
        engines.ClipFailure = new HttpRequestException("Still no credits");
        await TranscribeAgainAsync();

        viewModel.ShowsLoss.ShouldBeTrue();
        viewModel.LossText.ShouldBe("It did not work yet. Still no credits.");
        viewModel.CanTranscribeAgain.ShouldBeTrue();
        window!.Text.ShouldBeEmpty();

        engines.ClipFailure = null;
        engines.ClipText = "Da ist es.";
        await TranscribeAgainAsync();
        window.Text.ShouldBe("Da ist es.");
    }

    [AvaloniaFact]
    public async Task A_take_goes_on_when_speech_to_text_cannot_be_reached_at_all()
    {
        await OpenAsync();
        var connecting = engines.NextStart = new TaskCompletionSource();
        var starting = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        connecting.SetException(new IOException("No such host is known"));
        await starting;
        await SettleAsync();

        viewModel.IsRecording.ShouldBeTrue();
        capture.IsCapturing.ShouldBeTrue();
        viewModel.LossTitle.ShouldBe("Still recording. Your words are safe.");
        viewModel.LossText.ShouldStartWith("No such host is known.");
        viewModel.PageHint.ShouldBe("Recording, without the text for now.");

        await SayAsync(7, packets: 2);
        await PressRecordAsync();
        engines.ClipText = "Im Zug gesagt.";
        await TranscribeAgainAsync();

        engines.Clips.ShouldHaveSingleItem().Length.ShouldBe(640);
        window!.Text.ShouldBe("Im Zug gesagt.");
    }

    [AvaloniaFact]
    public async Task Nothing_said_is_nothing_saved()
    {
        await OpenAsync();
        await PressRecordAsync();
        await RunOutOfCreditsAsync();
        await PressRecordAsync();

        viewModel.HasLoss.ShouldBeFalse();
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("credits are used up");
    }

    [AvaloniaFact]
    public async Task A_microphone_that_does_not_open_leaves_nothing_behind()
    {
        await OpenAsync();
        var connecting = engines.NextStart = new TaskCompletionSource();
        capture.Refusal = new InvalidOperationException("in use");
        var starting = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        connecting.SetException(new IOException("No such host is known"));
        await starting;
        await SettleAsync();

        viewModel.IsRecording.ShouldBeFalse();
        viewModel.HasLoss.ShouldBeFalse();
        viewModel.StatusMessage.ShouldContain("could not start: in use");
    }

    [AvaloniaFact]
    public async Task It_waits_for_a_take_that_has_begun_in_the_meantime()
    {
        await OpenAsync();
        await LoseTakeAsync(1);
        engines.ClipGate = new TaskCompletionSource();
        engines.ClipText = "Das Verlorene.";
        var fetching = viewModel.TranscribeAgainCommand.ExecuteAsync(null);
        await SettleAsync();
        viewModel.TranscribeAgainText.ShouldBe("Transcribing\u2026");
        viewModel.CanTranscribeAgain.ShouldBeFalse();

        await PressRecordAsync();
        await SayAsync(2);
        engines.Last!.Commit("Das Neue");
        engines.ClipGate.SetResult();
        await fetching;
        await SettleAsync();
        window!.Text.ShouldBe("Das Neue");
        engines.Last!.Commit("geht weiter.");
        await PressRecordAsync();

        window.Text.ShouldBe("Das Verlorene. Das Neue geht weiter.");
        viewModel.HasLoss.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task It_waits_for_Claude()
    {
        await OpenAsync();
        await LoseTakeAsync(1);
        window!.Text = "Ein Satz.";
        engines.ClipGate = new TaskCompletionSource();
        engines.ClipText = "Das Verlorene.";
        var fetching = viewModel.TranscribeAgainCommand.ExecuteAsync(null);
        await SettleAsync();

        claude.AsyncBehaviour = async (_, path) =>
        {
            engines.ClipGate.SetResult();
            await fetching;
            await SettleAsync();
            window.Text.ShouldBe("Ein Satz.");
            File.WriteAllText(path, "Ein besserer Satz.");
            return new CommandResult(true, "Besser.", "{}", TimeSpan.FromSeconds(1));
        };
        viewModel.Composer.Text = "besser";
        await viewModel.Composer.SubmitCommand.ExecuteAsync(null);
        await fetching;
        await SettleAsync();

        window.Text.ShouldBe("Das Verlorene. Ein besserer Satz.");
    }

    [AvaloniaFact]
    public async Task A_page_that_has_changed_keeps_what_is_on_it()
    {
        await OpenAsync();
        await PressRecordAsync();
        await SayAsync(1);
        engines.Last!.Commit("Der Anfang");
        await RunOutOfCreditsAsync();
        await PressRecordAsync();
        window!.Text = "Umgeschrieben.";

        engines.ClipText = "Der Anfang und das Ende.";
        await TranscribeAgainAsync();

        window.Text.ShouldBe("Umgeschrieben. Der Anfang und das Ende.");
    }

    [AvaloniaFact]
    public async Task Only_the_part_that_is_missing_when_a_command_came_between()
    {
        await OpenAsync();
        await PressRecordAsync();
        await SayAsync(1);
        engines.Last!.Commit("Eins.");
        viewModel.Composer.Text = "nichts";
        claude.Behaviour = (_, _) => new CommandResult(true, "Nichts.", "{}", TimeSpan.FromSeconds(1));
        await viewModel.Composer.SubmitCommand.ExecuteAsync(null);
        await SettleAsync();
        viewModel.IsRecording.ShouldBeTrue();

        await SayAsync(2);
        await RunOutOfCreditsAsync();
        await PressRecordAsync();
        engines.ClipText = "Zwei.";
        await TranscribeAgainAsync();

        engines.Clips.ShouldHaveSingleItem().ShouldBe(Enumerable.Repeat((byte)2, 320));
        window!.Text.ShouldBe("Eins. Zwei.");
    }

    [AvaloniaFact]
    public async Task A_part_that_is_missing_is_not_sent_without_a_word()
    {
        await OpenAsync(zen: true);
        await PressRecordAsync();
        await SayAsync(1);
        engines.Last!.Commit("Der Anfang");
        await RunOutOfCreditsAsync();

        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        await SettleAsync();

        herdr.Pasted.ShouldBeEmpty();
        viewModel.LossText.ShouldBe("Your ElevenLabs credits are used up. Not sent to herdr.");

        engines.ClipText = "Der Anfang und das Ende.";
        await TranscribeAgainAsync();
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        herdr.Pasted.ShouldHaveSingleItem().ShouldBe("Der Anfang und das Ende.");
    }

    [AvaloniaFact]
    public async Task Zen_mode_says_it_beside_the_row()
    {
        await OpenAsync(zen: true);
        var notice = window!.FindControl<Popup>("ZenNotice")!;
        await PressRecordAsync();
        await SayAsync(1);
        notice.IsOpen.ShouldBeFalse();

        await RunOutOfCreditsAsync();
        notice.IsOpen.ShouldBeTrue();
        Words(notice).ShouldContain("Still recording. Your words are safe.");
        Words(notice).ShouldContain("Open folder");
        Words(notice).ShouldNotContain("Transcribe again");

        await PressRecordAsync();
        Words(notice).ShouldContain("Transcribe again");

        viewModel.DismissLossCommand.Execute(null);
        await SettleAsync();
        notice.IsOpen.ShouldBeFalse();
    }

    private static List<string?> Words(Popup popup) =>
    [
        .. ((Visual)popup.Child!).GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text),
    ];

    [AvaloniaFact]
    public async Task Dismissed_is_not_forgotten()
    {
        await OpenAsync();
        await PressRecordAsync();
        await SayAsync(1);
        await RunOutOfCreditsAsync();
        viewModel.DismissLossCommand.Execute(null);
        viewModel.ShowsLoss.ShouldBeFalse();

        await PressRecordAsync();
        viewModel.ShowsLoss.ShouldBeTrue("now there is something to be done about it");
        viewModel.DismissLossCommand.Execute(null);

        viewModel.ShowsLoss.ShouldBeFalse();
        viewModel.HasLoss.ShouldBeTrue("it is still in the menu");
        viewModel.CanTranscribeAgain.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task The_folder_opens_on_a_file_that_can_be_played()
    {
        await OpenAsync();
        viewModel.OpenFolderCommand.Execute(null);
        shown.ShouldBe([viewModel.DocumentPath]);

        await PressRecordAsync();
        await SayAsync(1, packets: 4);
        viewModel.OpenFolderCommand.Execute(null);

        shown[^1].ShouldBe(Wav);
        using var file = new FileStream(Wav, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var header = new byte[44];
        file.ReadExactly(header);
        BitConverter.ToUInt32(header, 40).ShouldBe(4u * 320);
        file.Length.ShouldBe(44 + (4 * 320));
    }

    [AvaloniaFact]
    public async Task A_recording_without_words_is_said_to_be_one()
    {
        await OpenAsync();
        await LoseTakeAsync(1);
        engines.ClipText = " ";
        await TranscribeAgainAsync();

        viewModel.HasLoss.ShouldBeFalse();
        viewModel.StatusMessage.ShouldBe("No words were heard in that recording.");
        viewModel.CanRevert.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_full_disk_does_not_take_the_words_with_it()
    {
        // The only place where a disk can be full on demand.
        if (!OperatingSystem.IsLinux())
            return;

        await OpenAsync();
        File.CreateSymbolicLink(Wav, "/dev/full");
        await PressRecordAsync();
        await SayAsync(1, packets: 40);

        engines.Last!.PushedBytes.ShouldBe(40 * 320);
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("audio file could not be written");

        await RunOutOfCreditsAsync();
        viewModel.LossTitle.ShouldBe("Your words are not being kept.");
        await PressRecordAsync();
        viewModel.LossTitle.ShouldBe("Part of your recording is safe.");
    }

    [AvaloniaFact]
    public async Task What_was_fetched_during_a_take_is_written_when_the_window_closes()
    {
        await OpenAsync();
        await LoseTakeAsync(1);
        engines.ClipGate = new TaskCompletionSource();
        engines.ClipText = "Das Verlorene.";
        var fetching = viewModel.TranscribeAgainCommand.ExecuteAsync(null);
        await PressRecordAsync();
        engines.ClipGate.SetResult();
        await fetching;
        await SettleAsync();

        viewModel.Shutdown();

        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Das Verlorene.");
    }

    public void Dispose()
    {
        viewModel?.Shutdown();
        window?.Close();
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, null);
        TestDirectories.Delete(workspace);
    }
}
