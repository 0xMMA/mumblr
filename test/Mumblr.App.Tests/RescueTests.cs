using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mumblr.App.Updates;
using Mumblr.App.ViewModels;
using Mumblr.App.Views;
using Mumblr.Core.Audio;
using Mumblr.Core.Commands;
using Mumblr.Core.Config;
using Mumblr.Core.Documents;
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

    private readonly FakeUpdateService updates = new();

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
            workspace, window, store, new FakeDeviceEnumerator(), capture, new FakeHotkeyService(), claude, engines, updates,
            skills: new FakeSkills(), fileWatcherFactory: (_, _, _) => new NoWatcher(), herdr: herdr)
        {
            ShowHerdr = _ => true,
            DoubleClick = TimeSpan.Zero,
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

    /// <summary>A tenth of a second, which is the least there can be a word in.</summary>
    private const int Packet = 3200;

    private async Task SayAsync(byte sound, int packets = 1)
    {
        for (var i = 0; i < packets; i++)
            capture.Emit([.. Enumerable.Repeat(sound, Packet)]);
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
        new FileInfo(Wav).Length.ShouldBe(44 + (10 * Packet));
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

        engines.Clips.ShouldHaveSingleItem().ShouldBe(Enumerable.Repeat((byte)1, 3 * Packet));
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

        engines.Clips.ShouldHaveSingleItem().Length.ShouldBe(2 * Packet);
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

        engines.Clips.Select(c => (c.Length, c[0])).ShouldBe([(Packet, (byte)1), (Packet, (byte)3)]);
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
        engines.Clips.ShouldHaveSingleItem().ShouldBe(Enumerable.Repeat((byte)1, Packet));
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

        engines.Clips.ShouldHaveSingleItem().Length.ShouldBe(2 * Packet);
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

        engines.Clips.ShouldHaveSingleItem().ShouldBe(Enumerable.Repeat((byte)2, Packet));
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
        BitConverter.ToUInt32(header, 40).ShouldBe(4u * Packet);
        file.Length.ShouldBe(44 + (4 * Packet));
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

    /// <summary>A file on a disk that fills up, and gets room again.</summary>
    private sealed class Disk(string path) : FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 0)
    {
        public bool IsFull { get; set; }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (IsFull)
                throw new IOException("There is not enough space on the disk");
            base.Write(buffer);
        }
    }

    private async Task<Disk> OpenOnDiskAsync()
    {
        await OpenAsync();
        var disk = new Disk(Wav);
        viewModel.OpenWav = _ => new WavWriter(disk, ownsStream: true);
        return disk;
    }

    private List<string?> Notice() =>
    [
        .. window!.FindControl<Border>("LossBar")!.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text),
    ];

    [AvaloniaFact]
    public async Task A_full_disk_does_not_take_the_words_with_it()
    {
        var disk = await OpenOnDiskAsync();
        disk.IsFull = true;
        await PressRecordAsync();
        await SayAsync(1, packets: 4);

        engines.Last!.PushedBytes.ShouldBe(4 * Packet);
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("audio file could not be written");

        // Neither of the two, and nothing to be had afterwards.
        await RunOutOfCreditsAsync();
        Notice().ShouldContain("Your words are not being kept.");
        await PressRecordAsync();
        viewModel.HasLoss.ShouldBeFalse();
        viewModel.StatusMessage.ShouldContain("credits are used up");
    }

    [AvaloniaFact]
    public async Task A_disk_that_fills_up_afterwards_is_no_safe_place_either()
    {
        var disk = await OpenOnDiskAsync();
        await PressRecordAsync();
        await SayAsync(1, packets: 2);
        await RunOutOfCreditsAsync();
        Notice().ShouldContain("Still recording. Your words are safe.");

        disk.IsFull = true;
        await SayAsync(2);
        Notice().ShouldContain("Your words are not being kept.");

        disk.IsFull = false;
        await SayAsync(3);
        Notice().ShouldContain("Still recording. Your words are safe.");

        await PressRecordAsync();
        Notice().ShouldContain("Part of your recording is safe.");

        // What there is of it can be had, and is not out of step for the hole.
        engines.ClipText = "Ein Teil.";
        await TranscribeAgainAsync();
        engines.Clips.ShouldHaveSingleItem().ShouldBe([.. Enumerable.Repeat((byte)1, 2 * Packet), .. Enumerable.Repeat((byte)3, Packet)]);
        window!.Text.ShouldBe("Ein Teil.");

        await LoseTakeAsync(4);
        viewModel.LossTitle.ShouldBe("Your recording is safe.");
    }

    [AvaloniaFact]
    public async Task What_is_said_while_it_connects_is_not_lost()
    {
        await OpenAsync();
        var connecting = engines.NextStart = new TaskCompletionSource();
        var starting = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        viewModel.IsRecording.ShouldBeTrue();
        capture.IsCapturing.ShouldBeTrue();
        await SayAsync(1, packets: 3);
        viewModel.HasLoss.ShouldBeFalse();

        connecting.SetResult();
        await starting;
        await SayAsync(2);

        engines.Last!.PushedBytes.ShouldBe(4 * Packet);
        new FileInfo(Wav).Length.ShouldBe(44 + (4 * Packet));
    }

    [AvaloniaFact]
    public async Task A_line_on_which_nobody_answers_is_given_up()
    {
        await OpenAsync();
        viewModel.ConnectWithin = TimeSpan.FromMilliseconds(50);
        engines.NextStart = new TaskCompletionSource();
        var starting = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await SayAsync(1);
        await starting;
        await SettleAsync();

        viewModel.LossText.ShouldStartWith("ElevenLabs does not answer. Keep talking");
        await SayAsync(2);
        await PressRecordAsync();
        engines.ClipText = "Alles.";
        await TranscribeAgainAsync();
        engines.Clips.ShouldHaveSingleItem().Length.ShouldBe(2 * Packet);
        window!.Text.ShouldBe("Alles.");
    }

    [AvaloniaFact]
    public async Task Stopped_before_it_is_connected_it_still_gets_its_words()
    {
        await OpenAsync();
        var connecting = engines.NextStart = new TaskCompletionSource();
        var starting = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await SayAsync(1);
        engines.Last!.TextOnStop = "Ja.";
        var stopping = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await SettleAsync();
        capture.IsCapturing.ShouldBeFalse();
        viewModel.RecordButtonText.ShouldBe("Stopping");

        connecting.SetResult();
        await starting;
        await stopping;
        await SettleAsync();
        window!.Text.ShouldBe("Ja.");
        viewModel.HasLoss.ShouldBeFalse();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_old_text_does_not_leave_in_place_of_a_take_that_batch_has_lost(bool toHerdr)
    {
        herdr.Installed = toHerdr;
        await OpenAsync(zen: true, mode: SttMode.Batch);
        window!.Text = "Alter Text.";
        await PressRecordAsync();
        await SayAsync(1);
        engines.Last!.FailureRaisedOnStop = new HttpRequestException("Your ElevenLabs credits are used up");

        await (toHerdr ? viewModel.SendToHerdrCommand : viewModel.CopyAwayCommand).ExecuteAsync(null);
        await SettleAsync();

        herdr.Pasted.ShouldBeEmpty();
        window.Text.ShouldBe("Alter Text.");
        viewModel.LossText.ShouldBe($"Your ElevenLabs credits are used up. {(toHerdr ? "Not sent to herdr." : "Not copied.")}");
    }

    [AvaloniaFact]
    public async Task Credits_for_one_of_two_do_not_change_their_order()
    {
        await OpenAsync();
        foreach (var (sound, arrived) in new[] { ((byte)1, "Eins Anfang"), ((byte)2, "Zwei Anfang") })
        {
            await PressRecordAsync();
            await SayAsync(sound);
            engines.Last!.Commit(arrived);
            await RunOutOfCreditsAsync();
            await PressRecordAsync();
        }

        engines.ClipAnswer = clip => clip[0] == 1 ? "Eins Anfang und Ende." : throw new HttpRequestException("Your ElevenLabs credits are used up");
        await TranscribeAgainAsync();
        window!.Text.ShouldBe("Eins Anfang und Ende. Zwei Anfang");
        viewModel.LossText.ShouldBe("It did not work yet. Your ElevenLabs credits are used up.");

        engines.ClipAnswer = _ => "Zwei Anfang und Ende.";
        await TranscribeAgainAsync();
        window.Text.ShouldBe("Eins Anfang und Ende. Zwei Anfang und Ende.");
        viewModel.CanRestoreRaw.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task One_that_never_works_does_not_stand_in_front_of_the_others()
    {
        await OpenAsync();
        await LoseTakeAsync(1);
        await LoseTakeAsync(2);
        engines.ClipAnswer = clip => clip[0] == 2 ? "Zwei." : throw new HttpRequestException("No");
        await TranscribeAgainAsync();
        window!.Text.ShouldBe("Zwei.");
        viewModel.HasLoss.ShouldBeTrue();

        engines.ClipAnswer = _ => "Eins.";
        await TranscribeAgainAsync();
        window.Text.ShouldBe("Eins. Zwei.");
        viewModel.CanRestoreRaw.ShouldBeFalse();
        Raw.ShouldBe("Zwei.\n\nEins.");
    }

    [AvaloniaFact]
    public async Task One_that_still_waits_keeps_its_place_when_a_later_one_goes_in_front_of_it()
    {
        await OpenAsync();
        window!.Text = "Vorn. Hinten.";
        window.CaretOffset = 5;
        await LoseTakeAsync(1);
        window.CaretOffset = 0;
        await LoseTakeAsync(2);

        engines.ClipAnswer = clip => clip[0] == 2 ? "Zwei." : throw new HttpRequestException("No");
        await TranscribeAgainAsync();
        engines.ClipAnswer = _ => "Eins.";
        await TranscribeAgainAsync();
        window.Text.ShouldBe("Zwei. Vorn. Eins. Hinten.");
    }

    [AvaloniaFact]
    public async Task The_raw_file_has_them_in_the_order_they_were_said()
    {
        await OpenAsync();
        await LoseTakeAsync(1);
        await LoseTakeAsync(2);
        await LoseTakeAsync(3);
        engines.ClipAnswer = clip => clip[0] switch { 1 => "Eins.", 2 => "Zwei.", _ => "Drei." };
        await TranscribeAgainAsync();

        window!.Text.ShouldBe("Eins. Zwei. Drei.");
        Raw.ShouldBe("Eins.\n\nZwei.\n\nDrei.");
    }

    [AvaloniaFact]
    public async Task A_microphone_that_is_gone_keeps_nothing()
    {
        await OpenAsync();
        await PressRecordAsync();
        await SayAsync(1);
        await RunOutOfCreditsAsync();
        capture.Fail(new InvalidOperationException("unplugged"));
        await SettleAsync();

        Notice().ShouldContain("Your recording is safe.");
        viewModel.LossText.ShouldBe("Your ElevenLabs credits are used up.");
        viewModel.StatusMessage.ShouldContain("unplugged");
    }

    [AvaloniaFact]
    public async Task Writing_goes_on_where_it_was()
    {
        await OpenAsync();
        window!.Text = "Vorher.";
        await LoseTakeAsync(1);
        window.Text = "Und vorher.";
        window.CaretOffset = 3;
        engines.ClipText = "Das Verlorene.";
        await TranscribeAgainAsync();

        window.Text.ShouldBe("Und vorher. Das Verlorene.");
        window.CaretOffset.ShouldBe(3);
    }

    [AvaloniaFact]
    public async Task Something_changed_further_up_does_not_double_it()
    {
        await OpenAsync();
        window!.Text = "Vorher.";
        await PressRecordAsync();
        await SayAsync(1);
        engines.Last!.Commit("Der Anfang vom Ende");
        await RunOutOfCreditsAsync();
        await PressRecordAsync();
        window.Text = "Davor. Der Anfang vom Ende";

        engines.ClipText = "Der Anfang vom Ende ist da.";
        await TranscribeAgainAsync();
        window.Text.ShouldBe("Davor. Der Anfang vom Ende ist da.");
    }

    [AvaloniaFact]
    public async Task Said_twice_it_says_so()
    {
        await OpenAsync();
        await PressRecordAsync();
        await SayAsync(1);
        engines.Last!.Commit("Der Anfang");
        await RunOutOfCreditsAsync();
        await PressRecordAsync();
        window!.Text = "Der verbesserte Anfang";

        engines.ClipText = "Der Anfang und das Ende.";
        await TranscribeAgainAsync();
        viewModel.CurrentEdit!.Headline.ShouldContain("there twice");
    }

    [AvaloniaFact]
    public async Task On_a_cleared_page_nothing_is_there_twice()
    {
        await OpenAsync();
        await PressRecordAsync();
        await SayAsync(1);
        engines.Last!.Commit("Der Anfang");
        await RunOutOfCreditsAsync();
        await PressRecordAsync();
        window!.Text = string.Empty;

        engines.ClipText = "Der Anfang und das Ende.";
        await TranscribeAgainAsync();
        window.Text.ShouldBe("Der Anfang und das Ende.");
        viewModel.CurrentEdit!.Headline.ShouldBe("Your recording is on the page.");
    }

    [AvaloniaFact]
    public async Task An_update_leaves_what_is_missing_to_the_list()
    {
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9";
        await OpenAsync();
        await LoseTakeAsync(1);

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);

        updates.ApplyAttempts.ShouldBe(1);
        Recording.CountMissing(workspace).ShouldBe(0, "this window still has it");
        Recording.In(workspace, viewModel.DocumentPath).ShouldHaveSingleItem().State.ShouldBe(RecordingState.Missing);
    }

    [AvaloniaFact]
    public async Task An_update_waits_for_a_text_that_is_on_its_way()
    {
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9";
        await OpenAsync();
        await LoseTakeAsync(1);
        engines.ClipGate = new TaskCompletionSource();
        engines.ClipText = "Da.";
        var fetching = viewModel.TranscribeAgainCommand.ExecuteAsync(null);

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        updates.ApplyAttempts.ShouldBe(0);
        viewModel.StatusMessage.ShouldContain("being transcribed again");

        engines.ClipGate.SetResult();
        await fetching;
        await SettleAsync();
        viewModel.IsWarning.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Closing_the_window_does_not_wait_for_a_connection()
    {
        await OpenAsync();
        engines.NextStart = new TaskCompletionSource();
        _ = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await SayAsync(1);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        viewModel.Shutdown();
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(3));
        File.ReadAllBytes(Wav).Length.ShouldBe(44 + Packet);
    }

    [AvaloniaFact]
    public async Task Fetched_from_the_menu_it_shows_what_it_does()
    {
        await OpenAsync();
        await LoseTakeAsync(1);
        viewModel.DismissLossCommand.Execute(null);
        engines.ClipGate = new TaskCompletionSource();
        var fetching = viewModel.TranscribeAgainCommand.ExecuteAsync(null);
        await SettleAsync();

        Notice().ShouldContain("Transcribing it once more. A long one takes a while.");
        engines.ClipGate.SetResult();
        await fetching;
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
