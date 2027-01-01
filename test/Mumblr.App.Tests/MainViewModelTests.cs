using Mumblr.App.Updates;
using System.Net.Http;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Mumblr.App.ViewModels;
using Mumblr.Core.Commands;
using Mumblr.Core.Config;
using Mumblr.Core.Hotkeys;
using Mumblr.Core.Skills;
using Mumblr.Core.State;
using Mumblr.Core.Stt;

namespace Mumblr.App.Tests;

[Collection(ApiKeyCollection.Name)]
public sealed class MainViewModelTests : IDisposable
{
    private readonly string workspace = Path.Combine(Path.GetTempPath(), $"mumblr-{Guid.NewGuid():N}");
    private readonly FakeEditorHost editor = new();
    private readonly FakeDeviceEnumerator devices = new();
    private readonly FakeCapture capture = new();
    private readonly FakeHotkeyService hotkeys = new();
    private readonly FakeSttEngineFactory engines = new();
    private readonly FakeClaudeRunner claude = new();
    private readonly FakeUpdateService updates = new();
    private readonly FakeHerdr herdr = new();
    private readonly FakeAttention attention = new();
    private readonly ConfigStore configStore;
    private readonly MumblrConfig config;
    private MainViewModel? viewModel;

    public MainViewModelTests()
    {
        Directory.CreateDirectory(workspace);
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, "test-key");

        configStore = new ConfigStore(Path.Combine(workspace, "config.json"));
        config = configStore.Load();
        config.MicrophoneDeviceId = "dev-1";
        config.MicrophoneDeviceName = "Yeti";
        // A first run writes the chords off; this suite drives them.
        config.Hotkeys.Enabled = true;
        configStore.Save(config);
    }

    /// <summary>
    /// A directory where the file should be: the atomic save cannot move over it on any platform.
    /// (A read-only attribute would do on Windows only; Linux lets a rename replace such a file.)
    /// </summary>
    private void MakeConfigUnwritable()
    {
        File.Delete(configStore.ConfigPath);
        Directory.CreateDirectory(configStore.ConfigPath);
    }

    /// <summary>
    /// A second mumblr window saving the shared file. Its own store, so its own idea of what was
    /// last written - which is what tells this window's echo from someone else's change.
    /// </summary>
    private void AnotherWindowWrites(Action<MumblrConfig> change)
    {
        var other = new ConfigStore(configStore.ConfigPath);
        var theirs = other.Load();
        change(theirs);
        other.Save(theirs);
    }

    private int herdrShown;
    private readonly FakeSkills skills = new();

    /// <summary>The window is named after the folder it dictates into.</summary>
    private string Title => $"{Path.GetFileName(workspace)} - mumblr";

    /// <summary>What the command field does: some words, then Enter.</summary>
    private async Task TypeCommandAsync(string command = "mach das kürzer")
    {
        viewModel!.Composer.Text = command;
        await viewModel.Composer.SubmitCommand.ExecuteAsync(null);
    }

    private MainViewModel CreateViewModel()
    {
        // No real FileSystemWatcher: it would post events into the dispatcher these tests pump,
        // from a thread-pool thread, on timing the test does not control. What the watcher feeds is
        // driven directly through OnConfigFileChanged instead.
        viewModel = new MainViewModel(
            workspace, editor, configStore, devices, capture, hotkeys, claude, engines, updates, attention,
            skills,
            fileWatcherFactory: (_, _, _) => new NoWatcher(),
            herdr: herdr)
        {
            // The real one would pull a herdr of whoever runs the tests to the front.
            ShowHerdr = _ => ++herdrShown > 0,
            DoubleClick = TimeSpan.Zero,
        };
        viewModel.Initialize();
        return viewModel;
    }

    private static async Task PumpAsync()
    {
        for (var i = 0; i < 8; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();
        }

        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Creates_the_dictation_file_on_start()
    {
        var viewModel = CreateViewModel();

        File.Exists(viewModel.DocumentPath).ShouldBeTrue();
        Path.GetFileName(viewModel.DocumentPath).ShouldStartWith("dictated-");
    }

    [AvaloniaFact]
    public void Selects_the_configured_microphone_instead_of_a_default()
    {
        var viewModel = CreateViewModel();

        viewModel.SelectedDevice.ShouldNotBeNull();
        viewModel.SelectedDevice!.Id.ShouldBe("dev-1");
    }

    [AvaloniaFact]
    public void Shows_the_picker_when_the_configured_microphone_is_gone()
    {
        devices.Devices.Clear();
        devices.Devices.Add(new Mumblr.Core.Audio.AudioDeviceInfo("dev-2", "Webcam"));

        var viewModel = CreateViewModel();

        viewModel.SelectedDevice.ShouldBeNull();
        viewModel.IsWarning.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task Recording_locks_the_editor_and_starts_the_engine()
    {
        var viewModel = CreateViewModel();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        viewModel.IsRecording.ShouldBeTrue();
        editor.IsReadOnly.ShouldBeTrue();
        engines.Last!.Started.ShouldBeTrue();
        capture.StartedWith.ShouldBe(["dev-1"]);
    }

    [AvaloniaFact]
    public async Task Refuses_to_record_without_a_microphone()
    {
        devices.Devices.Clear();
        var viewModel = CreateViewModel();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        viewModel.IsRecording.ShouldBeFalse();
        viewModel.IsWarning.ShouldBeTrue();
        editor.IsReadOnly.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Committed_segments_land_at_the_insert_marker()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Anfang Ende";
        editor.CaretOffset = 6; // right after "Anfang"

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("mitte");
        await PumpAsync();

        editor.Text.ShouldBe("Anfang mitte Ende");
    }

    [AvaloniaFact]
    public async Task Later_segments_follow_the_earlier_ones_in_order()
    {
        var viewModel = CreateViewModel();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("eins");
        engines.Last.Commit("zwei");
        await PumpAsync();

        editor.Text.ShouldBe("eins zwei");
    }

    [AvaloniaFact]
    public async Task Applies_the_dictionary_to_committed_text()
    {
        config.Dictionary = new Dictionary<string, string> { ["clod code"] = "Claude Code" };
        configStore.Save(config);

        var viewModel = CreateViewModel();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("dann macht clod code das");
        await PumpAsync();

        editor.Text.ShouldBe("dann macht Claude Code das");
    }

    [AvaloniaFact]
    public async Task Partials_are_shown_where_they_will_land_and_stay_out_of_the_text()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Anfang Ende";
        editor.CaretOffset = 6; // right after "Anfang"

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Partial("halb fertig");
        await PumpAsync();

        editor.Partial.ShouldBe((6, " halb fertig"));
        editor.Text.ShouldBe("Anfang Ende");

        engines.Last.Commit("Mitte");
        await PumpAsync();

        editor.Partial.Text.ShouldBeEmpty();
        editor.Text.ShouldBe("Anfang Mitte Ende");
    }

    [AvaloniaFact]
    public async Task Batch_text_arrives_on_stop()
    {
        var viewModel = CreateViewModel();
        viewModel.SelectedSttMode = SttMode.Batch;

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Options!.ModelId.ShouldBe(SttConfig.DefaultBatchModel);
        engines.Last.TextOnStop = "der ganze Take";

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        editor.Text.ShouldBe("der ganze Take");
    }

    [AvaloniaFact]
    public async Task Stop_flushes_the_file_and_leaves_the_clipboard_alone()
    {
        var viewModel = CreateViewModel();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("fertiger Text");
        await PumpAsync();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        viewModel.IsRecording.ShouldBeFalse();
        editor.IsReadOnly.ShouldBeFalse();
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("fertiger Text");

        // A take is several record/stop cycles plus a command; copying on each stop would
        // overwrite the clipboard with a version nobody asked for.
        editor.Clipboard.ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task Repeated_takes_never_touch_the_clipboard()
    {
        var viewModel = CreateViewModel();

        for (var take = 0; take < 3; take++)
        {
            await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
            engines.Last!.Commit($"Satz {take}");
            await PumpAsync();
            await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        }

        editor.Clipboard.ShouldBeNull();

        await viewModel.CopyCommand.ExecuteAsync(null);

        editor.Clipboard!.ShouldEndWith("Satz 0 Satz 1 Satz 2");
    }

    [AvaloniaFact]
    public async Task Audio_reaches_both_the_wav_file_and_the_engine()
    {
        var viewModel = CreateViewModel();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        capture.Emit(new byte[320]);
        await PumpAsync();

        engines.Last!.PushedBytes.ShouldBe(320);
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        viewModel.Shutdown();

        var wav = Path.ChangeExtension(viewModel.DocumentPath, ".wav");
        File.Exists(wav).ShouldBeTrue();
        new FileInfo(wav).Length.ShouldBe(44 + 320);
    }

    [AvaloniaFact]
    public async Task Hold_to_talk_runs_claude_and_reloads_the_file()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Erster Satz. Zweiter Satz.";
        claude.FileContentAfterRun = "Erster Satz.";

        hotkeys.PressCommandKey();
        await PumpAsync();
        capture.Emit(new byte[640]);
        hotkeys.ReleaseCommandKey();
        await PumpAsync();

        claude.Calls.Count.ShouldBe(1);
        claude.Calls[0].Command.ShouldBe("letzten Satz loeschen");
        claude.Calls[0].Path.ShouldBe(viewModel.DocumentPath);
        editor.Text.ShouldBe("Erster Satz.");
        viewModel.CommandLog.Count.ShouldBe(1);
        viewModel.CommandLog[0].Status.ShouldBe(CommandStatus.Succeeded);
        viewModel.CommandLog[0].Response.ShouldBe("Removed the last sentence.");
    }

    [AvaloniaFact]
    public async Task A_command_from_recording_pauses_and_resumes_channel_one()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var firstEngine = engines.Last!;

        hotkeys.PressCommandKey();
        await PumpAsync();

        firstEngine.Stopped.ShouldBeTrue();
        viewModel.IsCommanding.ShouldBeTrue();

        hotkeys.ReleaseCommandKey();
        await PumpAsync();

        viewModel.IsRecording.ShouldBeTrue();
        viewModel.IsCommanding.ShouldBeFalse();
        engines.Last.ShouldNotBe(firstEngine);
        engines.Last!.Started.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_command_started_inside_the_stop_window_ends_the_take_instead_of_resuming_it()
    {
        // Stopping a realtime backend waits for the last segment, or five seconds. A hold pressed
        // in there reaches Commanding before the stop reaches the machine, so TryStopRecording
        // failed silently and the command handed the session back to Recording: Stop was swallowed
        // and the taskbar started flashing again over a recording the user had ended.
        var viewModel = CreateViewModel();
        editor.Text = "Erster Satz. Zweiter Satz.";
        claude.FileContentAfterRun = "Erster Satz.";
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;

        var stopping = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        hotkeys.PressCommandKey();
        await PumpAsync();
        viewModel.IsSpeakingCommand.ShouldBeTrue();

        pause.SetResult();
        await stopping;
        capture.Emit(new byte[640]);
        hotkeys.ReleaseCommandKey();
        await PumpAsync();

        // Both presses are honoured: the command ran, changed the file, and the recording is over.
        claude.Calls.Count.ShouldBe(1);
        editor.Text.ShouldBe("Erster Satz.");
        viewModel.CommandLog[0].Status.ShouldBe(CommandStatus.Succeeded);
        viewModel.IsCommanding.ShouldBeFalse();
        viewModel.IsRecording.ShouldBeFalse();
        engines.Created.Count.ShouldBe(1);
        attention.Wanted.ShouldBeFalse();
        viewModel.WindowTitle.ShouldBe(Title);
    }

    [AvaloniaFact]
    public async Task A_typed_command_started_inside_the_stop_window_ends_the_take_too()
    {
        // The everyday shape of the same bug: stop, then reach for the command field before the backend has
        // let go.
        var viewModel = CreateViewModel();
        editor.Text = "Erster Satz. Zweiter Satz.";
        claude.FileContentAfterRun = "Erster Satz.";
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;

        var stopping = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var grammar = TypeCommandAsync();
        await PumpAsync();

        pause.SetResult();
        await stopping;
        await grammar;
        await PumpAsync();

        claude.Calls.Count.ShouldBe(1);
        editor.Text.ShouldBe("Erster Satz.");
        viewModel.IsRecording.ShouldBeFalse();
        engines.Created.Count.ShouldBe(1);
        attention.Wanted.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task The_command_log_never_touches_the_content_buffer()
    {
        var viewModel = CreateViewModel();
        editor.Text = "unveraendert";
        claude.Behaviour = (_, _) => new CommandResult(true, "nothing to do", "{}", TimeSpan.Zero);

        hotkeys.PressCommandKey();
        await PumpAsync();
        capture.Emit(new byte[640]);
        hotkeys.ReleaseCommandKey();
        await PumpAsync();

        editor.Text.ShouldBe("unveraendert");
        viewModel.CommandLog[0].CommandText.ShouldBe("letzten Satz loeschen");
    }

    [AvaloniaFact]
    public async Task Revert_restores_the_snapshot_from_before_the_command()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Erster Satz. Zweiter Satz.";
        claude.FileContentAfterRun = "Erster Satz.";

        hotkeys.PressCommandKey();
        await PumpAsync();
        capture.Emit(new byte[640]);
        hotkeys.ReleaseCommandKey();
        await PumpAsync();

        editor.Text.ShouldBe("Erster Satz.");
        viewModel.CanRevert.ShouldBeTrue();

        viewModel.RevertLastCommandCommand.Execute(null);

        editor.Text.ShouldBe("Erster Satz. Zweiter Satz.");
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Erster Satz. Zweiter Satz.");
        viewModel.CommandLog[0].Status.ShouldBe(CommandStatus.Reverted);
        viewModel.CanRevert.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_failing_command_is_logged_and_leaves_the_state_machine_idle()
    {
        var viewModel = CreateViewModel();
        engines.ClipFailure = new InvalidOperationException("no key");

        hotkeys.PressCommandKey();
        await PumpAsync();
        capture.Emit(new byte[640]);
        hotkeys.ReleaseCommandKey();
        await PumpAsync();

        viewModel.IsCommanding.ShouldBeFalse();
        viewModel.CommandLog[0].Status.ShouldBe(CommandStatus.Failed);
        claude.Calls.ShouldBeEmpty();
        // Said where the user was looking, and left there.
        viewModel.IsEditCardOpen.ShouldBeTrue();
        viewModel.IsEditCardExpiring.ShouldBeFalse();
        viewModel.CurrentEdit!.Headline.ShouldContain("no key");
    }

    [AvaloniaFact]
    public async Task The_toggle_hotkey_starts_and_stops_recording()
    {
        var viewModel = CreateViewModel();

        hotkeys.Trigger(HotkeyAction.ToggleRecording);
        await PumpAsync();
        viewModel.IsRecording.ShouldBeTrue();

        hotkeys.Trigger(HotkeyAction.ToggleRecording);
        await PumpAsync();
        viewModel.IsRecording.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task The_copy_hotkey_copies_without_stopping()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Zwischenstand";

        hotkeys.Trigger(HotkeyAction.Copy);
        await PumpAsync();

        editor.Clipboard!.ShouldEndWith("Zwischenstand");
    }

    [AvaloniaFact]
    public void Switching_the_stt_mode_is_persisted()
    {
        var viewModel = CreateViewModel();

        viewModel.SelectedSttMode = SttMode.Batch;

        new ConfigStore(configStore.ConfigPath).Load().SttMode.ShouldBe(SttMode.Batch);
    }

    [AvaloniaFact]
    public async Task A_rejected_transcription_survives_the_stop_message()
    {
        // The whole reason issue #1 looked silent: the request was refused, and the routine
        // stop line then overwrote the only trace of it.
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.FailureOnStop = new HttpRequestException("400 Some keyword contains invalid characters");

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("invalid characters");
        viewModel.StatusMessage.ShouldContain("stopped");
    }

    [AvaloniaFact]
    public async Task A_realtime_error_over_an_open_socket_survives_the_stop_message()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        engines.Last!.Fail(new InvalidOperationException("Each keyterm must be at most 20 characters."));
        await PumpAsync();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("20 characters");
    }

    [AvaloniaFact]
    public async Task An_ordinary_stop_still_reports_plainly()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.IsWarning.ShouldBeFalse();
        viewModel.StatusMessage.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task Keyterms_go_to_the_backend_as_repeated_parameters()
    {
        var viewModel = CreateViewModel();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        engines.Last!.Options!.KeytermsEncoding.ShouldBe("repeated");
    }

    [AvaloniaFact]
    public async Task The_command_log_names_the_model_that_answered()
    {
        var viewModel = CreateViewModel();

        hotkeys.PressCommandKey();
        await PumpAsync();
        capture.Emit(new byte[640]);
        hotkeys.ReleaseCommandKey();
        await PumpAsync();

        viewModel.CommandLog[0].Engine.ShouldBe("opus / high effort");
    }

    [AvaloniaFact]
    public async Task A_typed_command_runs_without_the_microphone()
    {
        var viewModel = CreateViewModel();
        editor.Text = "erster satz zweiter satz";
        claude.FileContentAfterRun = "Erster Satz. Zweiter Satz.";

        await TypeCommandAsync("mach Sätze daraus");
        await PumpAsync();

        claude.Calls.Single().Command.ShouldBe("mach Sätze daraus");
        editor.Text.ShouldBe("Erster Satz. Zweiter Satz.");
        viewModel.CommandLog[0].CommandText.ShouldBe("mach Sätze daraus");
        viewModel.CommandLog[0].Status.ShouldBe(CommandStatus.Succeeded);
        viewModel.IsCommanding.ShouldBeFalse();
        viewModel.IsRecording.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_typed_command_pauses_and_resumes_a_recording()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var firstEngine = engines.Last!;

        await TypeCommandAsync();
        await PumpAsync();

        firstEngine.Stopped.ShouldBeTrue();
        viewModel.IsRecording.ShouldBeTrue();
        engines.Last.ShouldNotBe(firstEngine);
    }

    [AvaloniaFact]
    public async Task A_typed_command_can_be_reverted_like_a_spoken_one()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Original.";
        claude.FileContentAfterRun = "Umgeschrieben.";

        await TypeCommandAsync();
        await PumpAsync();
        editor.Text.ShouldBe("Umgeschrieben.");

        viewModel.RevertLastCommandCommand.Execute(null);

        editor.Text.ShouldBe("Original.");
        viewModel.CommandLog[0].Status.ShouldBe(CommandStatus.Reverted);
    }

    [AvaloniaFact]
    public async Task A_typed_command_is_refused_while_another_command_runs()
    {
        var viewModel = CreateViewModel();
        hotkeys.PressCommandKey();
        await PumpAsync();

        // The hold is still down, so the session is Commanding and Enter must not start another.
        await TypeCommandAsync();
        await PumpAsync();

        viewModel.CommandLog.Count.ShouldBe(1);
        claude.Calls.ShouldBeEmpty();
        // Refused is not taken: retyping it is not the user's job.
        viewModel.Composer.Text.ShouldBe("mach das kürzer");
    }

    [AvaloniaFact]
    public void A_missing_key_is_reported_without_ever_holding_the_value()
    {
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, null);
        Environment.SetEnvironmentVariable(ApiKeyProvider.FallbackVariable, null);

        var viewModel = CreateViewModel();

        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain(ApiKeyProvider.PrimaryVariable);
    }

    [AvaloniaFact]
    public async Task The_backend_state_follows_the_recording()
    {
        var viewModel = CreateViewModel();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        viewModel.EngineStatus.ShouldBe("connected");

        engines.Last!.Fail(new InvalidOperationException("rejected"));
        await PumpAsync();
        viewModel.EngineStatus.ShouldBe("error");

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await PumpAsync();
        viewModel.EngineStatus.ShouldBe("idle");
    }

    [AvaloniaFact]
    public async Task Batch_says_it_is_buffering_rather_than_connected()
    {
        var viewModel = CreateViewModel();
        viewModel.SelectedSttMode = SttMode.Batch;

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        viewModel.EngineStatus.ShouldBe("buffering");
        // An empty page during a take looks broken unless it says when the words come.
        viewModel.PageHint.ShouldContain("when you stop");
    }

    [AvaloniaFact]
    public async Task The_character_count_follows_the_buffer()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        engines.Last!.Commit("Erster Satz.");
        await PumpAsync();

        viewModel.CharacterCount.ShouldBe(editor.Text.Length);
        viewModel.CharacterCount.ShouldBeGreaterThan(0);
    }

    [AvaloniaFact]
    public async Task Copying_mid_recording_does_not_erase_the_failure()
    {
        // The bug the review found: Copy and Undo both call Inform, so IsWarning could
        // not carry "this recording failed". Ctrl+Alt+C is a documented global hotkey, so the
        // sequence below is an ordinary Tuesday, not a contrivance.
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        engines.Last!.Fail(new InvalidOperationException("Each keyterm must be at most 20 characters."));
        await PumpAsync();

        await viewModel.CopyCommand.ExecuteAsync(null);
        await PumpAsync();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("20 characters");
    }

    [AvaloniaFact]
    public async Task A_failure_from_an_earlier_recording_does_not_haunt_the_next_one()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Fail(new InvalidOperationException("rejected"));
        await PumpAsync();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await PumpAsync();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.IsWarning.ShouldBeFalse();
        viewModel.StatusMessage.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task A_failing_command_is_still_on_show_after_the_recording_resumed()
    {
        var viewModel = CreateViewModel();
        claude.Behaviour = (_, _) => new CommandResult(false, "claude refused", "{}", TimeSpan.FromSeconds(2));

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await TypeCommandAsync();
        await PumpAsync();

        viewModel.IsEditCardOpen.ShouldBeTrue();
        viewModel.CurrentEdit!.Headline.ShouldBe("claude refused. Your text is unchanged.");
        viewModel.IsRecording.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_second_command_cannot_start_while_the_first_is_being_prepared()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        // Hold the pause open, so the second entry point fires inside the window rather than after.
        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;

        var first = TypeCommandAsync();
        viewModel.PressCommandButton();
        await PumpAsync();

        pause.SetResult();
        await first;
        await PumpAsync();

        claude.Calls.Count.ShouldBe(1);
        viewModel.CommandLog.Count.ShouldBe(1);
    }

    [AvaloniaFact]
    public void The_character_count_follows_typing()
    {
        var viewModel = CreateViewModel();

        editor.Type("getippt");

        viewModel.CharacterCount.ShouldBe("getippt".Length);
    }

    [AvaloniaFact]
    public async Task The_character_count_follows_a_revert()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Erster Satz. Zweiter Satz.";
        claude.FileContentAfterRun = "Erster Satz.";

        await TypeCommandAsync();
        await PumpAsync();
        viewModel.CharacterCount.ShouldBe("Erster Satz.".Length);

        viewModel.RevertLastCommandCommand.Execute(null);

        viewModel.CharacterCount.ShouldBe("Erster Satz. Zweiter Satz.".Length);
    }

    [AvaloniaFact]
    public async Task The_command_log_names_the_model_that_actually_answered()
    {
        var viewModel = CreateViewModel();
        claude.Behaviour = (_, _) => new CommandResult(true, "done", "{}", TimeSpan.FromSeconds(3), "claude-opus-4-6");

        await TypeCommandAsync();
        await PumpAsync();

        viewModel.CommandLog[0].Engine.ShouldBe("claude-opus-4-6 / high effort");
    }

    [AvaloniaFact]
    public async Task A_check_that_could_not_ask_never_claims_to_be_current()
    {
        var viewModel = CreateViewModel();
        updates.Outcome = UpdateService.UpdateCheck.Failed;

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("Could not reach");
        viewModel.HasUpdate.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task The_version_button_says_that_it_is_checking()
    {
        // The check downloads the package as part of answering, and for a self-contained build
        // that is minutes on a slow line. The button used to read the running version throughout,
        // so the only thing to do with it was press it again.
        var viewModel = CreateViewModel();
        var gate = new TaskCompletionSource();
        updates.Gate = gate;

        var pressed = viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.VersionButtonText.ShouldStartWith("Checking for updates");

        gate.SetResult();
        await pressed;
        await PumpAsync();

        viewModel.VersionButtonText.ShouldBe($"Check for updates (v{viewModel.Version})");
    }

    [AvaloniaFact]
    public async Task The_version_button_counts_the_download_up()
    {
        var viewModel = CreateViewModel();
        var gate = new TaskCompletionSource();
        updates.Gate = gate;
        updates.DownloadProgress = [7, 42];
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9";

        var pressed = viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.VersionButtonText.ShouldBe("Downloading 42%");
        viewModel.ShowsUpdate.ShouldBeTrue();

        gate.SetResult();
        await pressed;
        await PumpAsync();

        viewModel.VersionButtonText.ShouldBe("Update to 0.9.9");
        viewModel.StatusMessage.ShouldContain("press \u201CUpdate\u201D");
    }

    [AvaloniaFact]
    public async Task Pressing_the_version_button_again_while_it_works_does_nothing()
    {
        var viewModel = CreateViewModel();
        await PumpAsync();

        // Starting up checks once by itself; this is about what the button adds on top of that.
        var before = updates.Checks;

        var gate = new TaskCompletionSource();
        updates.Gate = gate;

        var pressed = viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await PumpAsync();

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await PumpAsync();

        updates.Checks.ShouldBe(before + 1);

        gate.SetResult();
        await pressed;
    }

    [AvaloniaFact]
    public async Task An_update_that_is_no_longer_there_says_so_instead_of_nothing()
    {
        // The service refuses when it has nothing downloaded - a check that failed since dropped
        // it. Returning quietly there is exactly the button that does nothing when pressed.
        var viewModel = CreateViewModel();
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9";
        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await PumpAsync();

        updates.ApplyResult = false;
        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await PumpAsync();

        updates.ApplyAttempts.ShouldBe(1);
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("Check for updates again");
        viewModel.VersionButtonText.ShouldBe($"Check for updates (v{viewModel.Version})");
    }

    [AvaloniaFact]
    public async Task An_available_update_turns_the_version_button_into_an_install()
    {
        var viewModel = CreateViewModel();
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9";

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.HasUpdate.ShouldBeTrue();
        viewModel.VersionButtonText.ShouldBe("Update to 0.9.9");

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        updates.Applied.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_channel_with_no_release_is_not_reported_as_being_up_to_date()
    {
        // A preview install whose channel holds nothing - the betas were deleted, or none was ever
        // cut. Velopack answers that with the same null it uses for "you have the newest".
        var viewModel = CreateViewModel();
        updates.Outcome = UpdateService.UpdateCheck.NoReleases;

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("No release to update to");
        viewModel.HasUpdate.ShouldBeFalse();
    }

    [AvaloniaTheory]
    [InlineData(false, "Switch to pre-releases")]
    [InlineData(true, "Switch to stable releases")]
    public async Task Updates_are_of_the_kind_that_is_running_until_somebody_says_otherwise(bool runsPreRelease, string menu)
    {
        updates.RunsPreRelease = runsPreRelease;
        var viewModel = CreateViewModel();
        await PumpAsync();

        updates.AskedForPreReleases.ShouldBe([runsPreRelease]);
        viewModel.UpdateKindMenuText.ShouldBe(menu);
        configStore.Load().Updates.PreReleases.ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task Switching_the_kind_of_release_is_kept_and_looks_at_once()
    {
        var viewModel = CreateViewModel();
        await PumpAsync();
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9-beta.1";

        await viewModel.SwitchUpdateKindCommand.ExecuteAsync(null);

        updates.AskedForPreReleases.ShouldBe([false, true]);
        configStore.Load().Updates.PreReleases.ShouldBe(true);
        viewModel.UpdateKindMenuText.ShouldBe("Switch to stable releases");
        viewModel.VersionButtonText.ShouldBe("Update to 0.9.9-beta.1");

        // And back, before it was installed: it must not be on offer any more.
        updates.Outcome = UpdateService.UpdateCheck.UpToDate;
        await viewModel.SwitchUpdateKindCommand.ExecuteAsync(null);

        updates.AskedForPreReleases.ShouldBe([false, true, false]);
        configStore.Load().Updates.PreReleases.ShouldBe(false);
        viewModel.HasUpdate.ShouldBeFalse();
        viewModel.StatusMessage.ShouldBe($"v{viewModel.Version} is the latest build.");
    }

    [AvaloniaFact]
    public async Task Stable_on_a_pre_release_offers_the_way_back_and_does_not_call_it_an_update()
    {
        updates.RunsPreRelease = true;
        var viewModel = CreateViewModel();
        await PumpAsync();
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.3.2";
        updates.IsWayBack = true;

        await viewModel.SwitchUpdateKindCommand.ExecuteAsync(null);

        viewModel.VersionButtonText.ShouldBe("Go back to 0.3.2");
        viewModel.StatusMessage.ShouldContain("latest stable release");
        updates.Applied.ShouldBeFalse();

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        updates.Applied.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task Switching_during_a_download_drops_it_and_the_last_choice_counts()
    {
        // The check at every start downloads too, which takes minutes on a slow line.
        updates.RunsPreRelease = true;
        updates.Gate = new TaskCompletionSource();
        updates.DownloadProgress = [42];
        var viewModel = CreateViewModel();
        await PumpAsync();
        viewModel.VersionButtonText.ShouldBe("Downloading 42%");

        var toStable = viewModel.SwitchUpdateKindCommand.ExecuteAsync(null);
        var andBack = viewModel.SwitchUpdateKindCommand.ExecuteAsync(null);
        await PumpAsync();
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9-beta.2";
        updates.Gate.SetResult();
        await toStable;
        await andBack;
        await PumpAsync();

        updates.AskedForPreReleases[^1].ShouldBeTrue();
        configStore.Load().Updates.PreReleases.ShouldBe(true);
        viewModel.VersionButtonText.ShouldBe("Update to 0.9.9-beta.2");
        viewModel.UpdateActivity.ShouldBe(UpdateActivity.None);
    }

    [AvaloniaFact]
    public async Task A_switch_that_could_not_be_saved_still_says_so_after_looking()
    {
        var viewModel = CreateViewModel();
        await PumpAsync();
        MakeConfigUnwritable();

        await viewModel.SwitchUpdateKindCommand.ExecuteAsync(null);

        updates.AskedForPreReleases.ShouldBe([false, true]);
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("settings file could not be saved");
    }

    [AvaloniaFact]
    public async Task A_failed_check_is_forgotten_once_one_got_through()
    {
        var viewModel = CreateViewModel();
        await PumpAsync();
        updates.Outcome = UpdateService.UpdateCheck.Failed;
        await viewModel.SwitchUpdateKindCommand.ExecuteAsync(null);
        viewModel.IsWarning.ShouldBeTrue();

        updates.Outcome = UpdateService.UpdateCheck.UpToDate;
        await viewModel.SwitchUpdateKindCommand.ExecuteAsync(null);

        viewModel.IsWarning.ShouldBeFalse();
        viewModel.StatusMessage.ShouldContain("latest build");
    }

    [AvaloniaFact]
    public async Task What_goes_wrong_in_a_recording_is_not_covered_by_the_answer_to_a_check()
    {
        var viewModel = CreateViewModel();
        await PumpAsync();
        updates.Gate = new TaskCompletionSource();
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9";
        var switching = viewModel.SwitchUpdateKindCommand.ExecuteAsync(null);
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Fail(new InvalidOperationException("connection lost"));
        await PumpAsync();

        updates.Gate.SetResult();
        await switching;

        viewModel.ShowsLoss.ShouldBeTrue();
        viewModel.LossText.ShouldContain("connection lost");
        viewModel.HasUpdate.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task An_update_comes_back_in_the_same_folder_and_stays_on_pre_releases()
    {
        updates.RunsPreRelease = true;
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9";
        var viewModel = CreateViewModel();
        await PumpAsync();

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);

        updates.RestartedIn.ShouldBe(viewModel.TargetDirectory);
        // 0.9.9 is stable, and "follow what is running" would end the pre-releases with it.
        configStore.Load().Updates.PreReleases.ShouldBe(true);
    }

    [AvaloniaFact]
    public async Task An_update_does_not_close_other_windows_under_the_user()
    {
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9";
        updates.OtherWindowsAreOpen = true;
        var viewModel = CreateViewModel();
        await PumpAsync();

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);

        updates.ApplyAttempts.ShouldBe(0);
        viewModel.StatusMessage.ShouldContain("Another mumblr window");
        viewModel.HasUpdate.ShouldBeTrue();
        viewModel.UpdateActivity.ShouldBe(UpdateActivity.None);
    }

    [AvaloniaFact]
    public async Task An_updater_that_does_not_start_is_said_and_lets_go()
    {
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9";
        updates.ApplyFailure = new FileNotFoundException("Update.exe is missing");
        var viewModel = CreateViewModel();
        await PumpAsync();

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);

        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("Update.exe is missing");
        viewModel.UpdateActivity.ShouldBe(UpdateActivity.None);
    }

    [AvaloniaFact]
    public async Task The_kind_of_release_picked_in_another_window_counts_here_too()
    {
        var viewModel = CreateViewModel();
        await PumpAsync();

        AnotherWindowWrites(c => c.Updates.PreReleases = true);
        viewModel.OnConfigFileChanged();
        await PumpAsync();

        viewModel.UpdateKindMenuText.ShouldBe("Switch to stable releases");
        updates.AskedForPreReleases.ShouldBe([false, true]);
    }

    [AvaloniaFact]
    public async Task An_unpackaged_build_says_so_instead_of_claiming_to_be_current()
    {
        var viewModel = CreateViewModel();
        updates.Outcome = UpdateService.UpdateCheck.NotInstalled;

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.StatusMessage.ShouldContain("replacing the folder");
        viewModel.IsWarning.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task An_up_to_date_check_says_the_running_version()
    {
        var viewModel = CreateViewModel();
        updates.Outcome = UpdateService.UpdateCheck.UpToDate;

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.StatusMessage.ShouldBe($"v{viewModel.Version} is the latest build.");
        viewModel.IsWarning.ShouldBeFalse();
    }

    [AvaloniaTheory]
    [InlineData("0.1.2+bebdcd0", "0.1.2")]
    [InlineData("0.1.3-alpha.0.4+abc123", "0.1.3-alpha.0.4")]
    [InlineData("0.1.2", "0.1.2")]
    public void The_commit_hash_is_trimmed_off_the_displayed_version(string informational, string expected)
    {
        MainViewModel.ResolveVersion(informational, "9.9.9").ShouldBe(expected);
    }

    [AvaloniaFact]
    public void Without_an_informational_version_the_assembly_version_stands_in()
    {
        MainViewModel.ResolveVersion(null, "1.2.3").ShouldBe("1.2.3");
        MainViewModel.ResolveVersion("  ", null).ShouldBe("dev");
    }

    [AvaloniaFact]
    public async Task A_key_up_during_a_typed_command_cannot_end_it()
    {
        // EndCommandAsync used to check only whether *a* command was active, never which one, so
        // the hold key's release failed a typed command's entry, unlocked the editor and
        // resumed channel 1 underneath it.
        var viewModel = CreateViewModel();
        editor.Text = "Vorher.";
        claude.FileContentAfterRun = "Nachher.";
        var gate = new TaskCompletionSource<CommandResult>();
        claude.AsyncBehaviour = (_, _) => gate.Task;

        var running = TypeCommandAsync();
        await PumpAsync();

        viewModel.ReleaseCommandButton();
        await PumpAsync();

        // While claude is still working the entry must still be Running and the editor still
        // locked. The release used to fail this entry and resume channel 1 underneath it.
        viewModel.CommandLog[0].Status.ShouldBe(CommandStatus.Running);
        viewModel.IsCommanding.ShouldBeTrue();
        editor.IsReadOnly.ShouldBeTrue();

        gate.SetResult(new CommandResult(true, "done", "{}", TimeSpan.FromSeconds(1)));
        await running;
        await PumpAsync();

        viewModel.CommandLog.Count.ShouldBe(1);
        viewModel.CommandLog[0].Status.ShouldBe(CommandStatus.Succeeded);
        viewModel.IsCommanding.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_hold_shorter_than_the_pause_still_ends_the_command()
    {
        // Stopping a realtime backend waits for the last segment; a short hold ends entirely
        // inside that window, and the release used to be dropped on the floor - leaving the
        // session in Commanding with the microphone still running.
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;

        viewModel.PressCommandButton();
        viewModel.ReleaseCommandButton();
        await PumpAsync();

        pause.SetResult();
        await PumpAsync();

        viewModel.IsCommanding.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Copy_is_refused_while_claude_is_editing_the_file()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Der Buffer.";
        var gate = new TaskCompletionSource<CommandResult>();
        claude.AsyncBehaviour = (_, _) => gate.Task;

        var running = TypeCommandAsync();
        await PumpAsync();

        await viewModel.CopyCommand.ExecuteAsync(null);

        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("Claude is editing");
        editor.Clipboard.ShouldBeNull();

        gate.SetResult(new CommandResult(true, "done", "{}", TimeSpan.FromSeconds(1)));
        await running;
        await PumpAsync();
    }

    [AvaloniaFact]
    public async Task The_batch_backend_can_report_an_error_state()
    {
        var viewModel = CreateViewModel();
        viewModel.SelectedSttMode = SttMode.Batch;
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.FailureOnStop = new HttpRequestException("400 rejected");

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await PumpAsync();

        // Batch raises its failures only out of StopAsync, so this state was unreachable while
        // the status was cleared before that await.
        viewModel.EngineStatus.ShouldBe("error");
    }

    [AvaloniaFact]
    public async Task A_command_that_changed_nothing_says_so()
    {
        // claude can succeed and still do nothing - ask a question, decide there is nothing to
        // change. Reporting that as "done" makes a no-op look like work.
        var viewModel = CreateViewModel();
        editor.Text = "Unveraendert.";
        claude.Behaviour = (_, _) => new CommandResult(true, "Nothing needed changing.", "{}", TimeSpan.FromSeconds(2));

        await TypeCommandAsync();
        await PumpAsync();

        viewModel.CommandLog[0].Status.ShouldBe(CommandStatus.Unchanged);
        viewModel.CommandLog[0].Headline.ShouldBe("Nothing changed. Nothing needed changing.");
        editor.Text.ShouldBe("Unveraendert.");

        // It is an answer, not a problem - and an undo for it would do nothing when pressed.
        viewModel.IsWarning.ShouldBeFalse();
        viewModel.IsEditCardOpen.ShouldBeTrue();
        viewModel.CanRevert.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- hotkey switch

    [AvaloniaFact]
    public async Task Hotkeys_off_ignores_the_chords_and_unregisters_them()
    {
        var viewModel = CreateViewModel();

        viewModel.HotkeysEnabled = false;
        hotkeys.Trigger(HotkeyAction.ToggleRecording);
        await PumpAsync();

        // Belt and braces: the service is stopped, and a chord that fires anyway is dropped.
        hotkeys.Started.ShouldBeNull();
        viewModel.IsRecording.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Hotkeys_off_ignores_the_hold_key()
    {
        var viewModel = CreateViewModel();

        viewModel.HotkeysEnabled = false;
        hotkeys.PressCommandKey();
        await PumpAsync();

        viewModel.IsCommanding.ShouldBeFalse();
        viewModel.CommandLog.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task Hotkeys_on_again_registers_the_chords()
    {
        var viewModel = CreateViewModel();
        viewModel.HotkeysEnabled = false;

        viewModel.HotkeysEnabled = true;
        hotkeys.Trigger(HotkeyAction.ToggleRecording);
        await PumpAsync();

        hotkeys.Started.ShouldNotBeNull();
        viewModel.IsRecording.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_first_run_registers_no_chords_and_says_so()
    {
        File.Delete(configStore.ConfigPath);
        var viewModel = CreateViewModel();

        hotkeys.Trigger(HotkeyAction.ToggleRecording);
        await PumpAsync();

        hotkeys.Started.ShouldBeNull();
        viewModel.IsRecording.ShouldBeFalse();
        viewModel.HotkeyMenuText.ShouldBe("Turn global hotkeys on");
        viewModel.RecordButtonTooltip.ShouldNotContain("Ctrl+Alt+Space");
        // The one place that says what turning them on would give you.
        viewModel.HotkeySwitchTooltip.ShouldContain("Ctrl+Alt+Space");
    }

    [AvaloniaFact]
    public void Hotkeys_off_shows_on_the_switch_and_survives_a_restart()
    {
        var first = CreateViewModel();
        first.HotkeysEnabled = false;

        first.HotkeyMenuText.ShouldBe("Turn global hotkeys on");
        hotkeys.Stops.ShouldBe(1);
        configStore.Load().Hotkeys.Enabled.ShouldBeFalse();

        first.Shutdown();
        var second = CreateViewModel();

        second.HotkeysEnabled.ShouldBeFalse();
        second.HotkeyMenuText.ShouldBe("Turn global hotkeys on");
        hotkeys.Started.ShouldBeNull();
        hotkeys.Stops.ShouldBeGreaterThan(1);
    }

    [AvaloniaFact]
    public async Task The_switch_is_refused_while_a_command_is_starting()
    {
        // The window between key-down and the Commanding state - up to five seconds while a
        // realtime backend is paused - is where IsCommanding is still false but a hold is live.
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;

        hotkeys.PressCommandKey();
        await PumpAsync();
        viewModel.IsCommanding.ShouldBeFalse();
        viewModel.CanToggleHotkeys.ShouldBeFalse();

        viewModel.HotkeysEnabled = false;

        viewModel.HotkeysEnabled.ShouldBeTrue();
        viewModel.IsWarning.ShouldBeTrue();
        hotkeys.Stops.ShouldBe(0);

        pause.SetResult();
        hotkeys.ReleaseCommandKey();
        await PumpAsync();

        viewModel.CanToggleHotkeys.ShouldBeTrue();
    }

    [AvaloniaFact]
    public void Turning_hotkeys_off_when_the_config_cannot_be_saved_still_unhooks_and_warns()
    {
        // The switch is a privacy control: "off" must mean off even when persisting it fails.
        var viewModel = CreateViewModel();
        MakeConfigUnwritable();

        viewModel.HotkeysEnabled = false;

        hotkeys.Stops.ShouldBe(1);
        viewModel.HotkeysEnabled.ShouldBeFalse();
        viewModel.IsWarning.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_hotkey_service_that_refuses_to_start_does_not_advertise_the_chords()
    {
        // The tooltips used to name chords that were never registered.
        hotkeys.StartRefusal = "The previous hotkey thread did not stop - restart mumblr.";

        var viewModel = CreateViewModel();

        viewModel.RecordButtonTooltip.ShouldNotContain("Ctrl+Alt+Space");

        await PumpAsync();
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("did not stop");
    }

    [AvaloniaFact]
    public void A_stop_that_does_not_go_through_is_reported()
    {
        var viewModel = CreateViewModel();
        hotkeys.StopResult = false;

        viewModel.HotkeysEnabled = false;

        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("restart");
    }

    [AvaloniaFact]
    public async Task Hotkeys_off_ignores_a_stray_key_up_during_a_mouse_hold()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Erster Satz. Zweiter Satz.";
        claude.FileContentAfterRun = "Erster Satz.";
        viewModel.HotkeysEnabled = false;

        viewModel.PressCommandButton();
        await PumpAsync();
        hotkeys.ReleaseCommandKey();
        await PumpAsync();

        viewModel.IsCommanding.ShouldBeTrue();
        claude.Calls.ShouldBeEmpty();

        capture.Emit(new byte[640]);
        viewModel.ReleaseCommandButton();
        await PumpAsync();

        claude.Calls.Count.ShouldBe(1);
    }

    [AvaloniaFact]
    public async Task Hotkeys_cannot_be_turned_off_while_a_command_runs()
    {
        // Unhooking mid-hold would swallow the key-up and leave the command running until the
        // pause window ends, so the switch is refused while anything is in flight.
        var viewModel = CreateViewModel();
        var gate = new TaskCompletionSource<CommandResult>();
        claude.AsyncBehaviour = (_, _) => gate.Task;

        var running = TypeCommandAsync();
        await PumpAsync();
        viewModel.IsCommanding.ShouldBeTrue();

        viewModel.HotkeysEnabled = false;

        viewModel.HotkeysEnabled.ShouldBeTrue();
        viewModel.IsWarning.ShouldBeTrue();
        hotkeys.Started.ShouldNotBeNull();

        gate.SetResult(new CommandResult(true, "done", "{}", TimeSpan.FromSeconds(1)));
        await running;
    }

    [AvaloniaFact]
    public async Task Turning_hotkeys_off_does_not_stop_a_running_recording()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        viewModel.HotkeysEnabled = false;
        await PumpAsync();

        viewModel.IsRecording.ShouldBeTrue();
        engines.Last!.Stopped.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task The_mouse_hold_button_works_with_hotkeys_off()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Erster Satz. Zweiter Satz.";
        claude.FileContentAfterRun = "Erster Satz.";
        viewModel.HotkeysEnabled = false;

        viewModel.PressCommandButton();
        await PumpAsync();
        capture.Emit(new byte[640]);
        viewModel.ReleaseCommandButton();
        await PumpAsync();

        claude.Calls.Count.ShouldBe(1);
        editor.Text.ShouldBe("Erster Satz.");
    }

    // ---------------------------------------------------------------- the shared config file

    [AvaloniaFact]
    public void A_config_written_by_another_window_is_picked_up()
    {
        // One config.json, one per-repo window each: the second window's microphone used to reach
        // the first only on a restart, and whoever saved last silently won.
        var viewModel = CreateViewModel();

        AnotherWindowWrites(c => c.SttMode = SttMode.Batch);
        viewModel.OnConfigFileChanged();

        viewModel.SelectedSttMode.ShouldBe(SttMode.Batch);
        viewModel.StatusMessage.ShouldBe("The settings file changed and was reloaded.");
    }

    [AvaloniaFact]
    public void A_save_by_this_window_is_not_read_back_as_a_change()
    {
        // Every setting is saved as the whole file, so the window's own writes raise the same
        // events. Reloading them would restart the hotkey service on every microphone pick.
        var viewModel = CreateViewModel();
        viewModel.SelectedSttMode = SttMode.Batch;
        var statusBefore = viewModel.StatusMessage;
        var startsBefore = hotkeys.Starts;

        viewModel.OnConfigFileChanged();

        viewModel.StatusMessage.ShouldBe(statusBefore);
        hotkeys.Starts.ShouldBe(startsBefore);
    }

    [AvaloniaFact]
    public async Task A_config_change_during_a_take_waits_for_the_stop()
    {
        // Nobody asked for this reload, so it does not get to swap the backend, the microphone or
        // the hotkeys under a recording that is already running with the old ones.
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        AnotherWindowWrites(c => c.SttMode = SttMode.Batch);
        viewModel.OnConfigFileChanged();

        viewModel.SelectedSttMode.ShouldBe(SttMode.Realtime);

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.SelectedSttMode.ShouldBe(SttMode.Batch);

        viewModel.StatusMessage.ShouldBe("The settings file changed and was reloaded.");
    }

    [AvaloniaFact]
    public async Task A_config_change_does_not_land_while_a_hold_is_only_starting()
    {
        // Between the hold key going down and the Commanding state there are up to five seconds
        // while channel 1 is paused. The machine still reads Recording and activeCommand is still
        // null in there, but a key is physically held: reloading would reinstall the keyboard hook
        // underneath it and the key-up would never be seen.
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        AnotherWindowWrites(c => c.SttMode = SttMode.Batch);
        viewModel.OnConfigFileChanged();

        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;

        hotkeys.PressCommandKey();
        await PumpAsync();

        // The stop lands while the hold is still starting, and takes the session to Idle.
        var startsBefore = hotkeys.Starts;
        var stopping = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.SelectedSttMode.ShouldBe(SttMode.Realtime);
        hotkeys.Starts.ShouldBe(startsBefore);

        pause.SetResult();
        await stopping;
        capture.Emit(new byte[640]);
        hotkeys.ReleaseCommandKey();
        await PumpAsync();

        viewModel.SelectedSttMode.ShouldBe(SttMode.Batch);
    }

    [AvaloniaFact]
    public void A_hotkey_switch_flipped_in_another_window_is_said_out_loud()
    {
        // The switch is a privacy control over a system-wide keyboard hook. Propagating "off" is
        // the point; "on" arriving by itself, from a window the user is not looking at, is the
        // half that must not be silent.
        var viewModel = CreateViewModel();
        viewModel.HotkeysEnabled.ShouldBeTrue();

        AnotherWindowWrites(c => c.Hotkeys.Enabled = false);
        viewModel.OnConfigFileChanged();

        viewModel.HotkeysEnabled.ShouldBeFalse();
        hotkeys.Started.ShouldBeNull();
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("turned the global hotkeys off");

        AnotherWindowWrites(c => c.Hotkeys.Enabled = true);
        viewModel.OnConfigFileChanged();

        viewModel.HotkeysEnabled.ShouldBeTrue();
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("turned the global hotkeys on");
    }

    [AvaloniaFact]
    public void A_config_that_cannot_be_parsed_is_not_adopted_as_defaults()
    {
        // Adopting defaults here loses every keyterm and chord in memory - and the next
        // setting change writes them over the file the user is in the middle of fixing.
        var viewModel = CreateViewModel();
        viewModel.SelectedSttMode = SttMode.Batch;

        File.WriteAllText(configStore.ConfigPath, "{ this is not json");
        viewModel.OnConfigFileChanged();

        viewModel.SelectedSttMode.ShouldBe(SttMode.Batch);
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("could not be read");
    }

    [AvaloniaFact]
    public void A_settings_file_that_cannot_be_read_is_never_written_over()
    {
        const string typo = "{ this is not json";
        File.WriteAllText(configStore.ConfigPath, typo);
        var viewModel = CreateViewModel();

        viewModel.SelectedSttMode = SttMode.Batch;

        File.ReadAllText(configStore.ConfigPath).ShouldBe(typo);
        viewModel.SelectedSttMode.ShouldBe(SttMode.Batch);
        viewModel.StatusMessage.ShouldContain("not saved");
    }

    [AvaloniaFact]
    public async Task A_setting_changed_here_goes_on_top_of_an_edit_that_is_waiting()
    {
        // The reload waits for the take to end. Saving this window's older copy in the meantime
        // threw the edit away before anybody had seen it.
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        AnotherWindowWrites(c => c.Keyterms = ["Aspire"]);
        viewModel.OnConfigFileChanged();

        // Twice: the first one writes the file, and what is on disk is then what this window wrote.
        viewModel.CopiesNote = false;
        viewModel.SelectedLanguage = "de";

        var saved = configStore.Load();
        saved.Keyterms.ShouldBe(["Aspire"]);
        saved.Copy.SpeechToTextNote.ShouldBeFalse();
        saved.Stt.LanguageCode.ShouldBe("de");

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await PumpAsync();
        viewModel.CopiesNote.ShouldBeFalse();
        viewModel.StatusMessage.ShouldBe("The settings file changed and was reloaded.");
    }

    [AvaloniaFact]
    public void A_broken_settings_file_that_is_deleted_makes_room_for_a_good_one()
    {
        File.WriteAllText(configStore.ConfigPath, "{ this is not json");
        var viewModel = CreateViewModel();
        File.Delete(configStore.ConfigPath);

        viewModel.SelectedSttMode = SttMode.Batch;
        viewModel.CopiesNote = false;

        var saved = configStore.Load();
        saved.SttMode.ShouldBe(SttMode.Batch);
        saved.Copy.SpeechToTextNote.ShouldBeFalse();
        viewModel.IsWarning.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Hotkeys_switched_off_stay_off_when_the_file_was_repaired_in_the_meantime()
    {
        var good = File.ReadAllText(configStore.ConfigPath);
        var viewModel = CreateViewModel();
        File.WriteAllText(configStore.ConfigPath, "{ this is not json");
        viewModel.OnConfigFileChanged();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        File.WriteAllText(configStore.ConfigPath, good);
        viewModel.OnConfigFileChanged();

        viewModel.HotkeysEnabled = false;
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await PumpAsync();

        viewModel.HotkeysEnabled.ShouldBeFalse();
        configStore.Load().Hotkeys.Enabled.ShouldBeFalse();
        viewModel.IsWarning.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_change_that_waited_for_a_recording_stopped_while_connecting_goes_in()
    {
        var viewModel = CreateViewModel();
        var connecting = new TaskCompletionSource();
        engines.NextStart = connecting;
        var starting = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        AnotherWindowWrites(c => c.Hotkeys.Enabled = false);
        viewModel.OnConfigFileChanged();
        viewModel.HotkeysEnabled.ShouldBeTrue();

        var stopping = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        connecting.SetResult();
        await starting;
        await stopping;

        viewModel.IsRecording.ShouldBeFalse();
        viewModel.HotkeysEnabled.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_settings_file_broken_during_a_take_is_said_when_it_ends()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        File.WriteAllText(configStore.ConfigPath, "{ this is not json");
        viewModel.OnConfigFileChanged();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("could not be read");

        // And neither a command nor the next take makes it go away: it is still true.
        await TypeCommandAsync();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("could not be read");
    }

    [AvaloniaFact]
    public void Applying_another_windows_config_does_not_write_it_straight_back()
    {
        // A reload that echoed the file back would wake the other window, and the two would write at
        // each other for as long as both are open. The layout gives it away: this file is not
        // formatted the way a save formats it.
        var viewModel = CreateViewModel();
        AnotherWindowWrites(c => c.SttMode = SttMode.Batch);

        var raw = File.ReadAllText(configStore.ConfigPath) + "\n\n\n";
        File.WriteAllText(configStore.ConfigPath, raw);

        viewModel.OnConfigFileChanged();

        viewModel.SelectedSttMode.ShouldBe(SttMode.Batch);
        File.ReadAllText(configStore.ConfigPath).ShouldBe(raw);
    }

    [AvaloniaFact]
    public async Task A_config_change_during_a_command_waits_for_it_to_finish()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Erster Satz. Zweiter Satz.";
        claude.FileContentAfterRun = "Erster Satz.";
        // Read out here rather than asserted inside the runner: a failed assertion in there is
        // caught by the command's own error handling and the test would pass on the wrong reason.
        SttMode? modeWhileClaudeRan = null;
        claude.AsyncBehaviour = async (_, _) =>
        {
            AnotherWindowWrites(c => c.SttMode = SttMode.Batch);
            viewModel!.OnConfigFileChanged();
            modeWhileClaudeRan = viewModel.SelectedSttMode;
            await Task.Yield();
            return new CommandResult(true, "Removed the last sentence.", "{}", TimeSpan.FromSeconds(1));
        };

        await TypeCommandAsync();
        await PumpAsync();

        claude.Calls.Count.ShouldBe(1);
        modeWhileClaudeRan.ShouldBe(SttMode.Realtime);
        viewModel.SelectedSttMode.ShouldBe(SttMode.Batch);
    }

    // ---------------------------------------------------------------- attention

    [AvaloniaFact]
    public async Task Recording_asks_for_attention_and_stopping_releases_it()
    {
        var viewModel = CreateViewModel();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        attention.Wanted.ShouldBeTrue();
        attention.Begins.ShouldBe(1);
        viewModel.WindowTitle.ShouldBe($"\u25CF Recording - {Title}");

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        attention.Wanted.ShouldBeFalse();
        attention.Begins.ShouldBe(1);
        viewModel.WindowTitle.ShouldBe(Title);
    }

    [AvaloniaFact]
    public async Task Shutting_down_during_a_recording_releases_the_attention()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        viewModel.Shutdown();

        attention.Wanted.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Closing_the_window_mid_take_still_gets_the_last_words()
    {
        // Shutdown blocks the thread the stop used to come back on. With a stop that takes any time at
        // all, as every real one does, the app hung there and the text never reached the file.
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Schon da.");
        engines.Last.StopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engines.Last.TextOnStop = "Und das Ende.";
        _ = Task.Delay(100, TestContext.Current.CancellationToken).ContinueWith(_ => engines.Last.StopGate.SetResult(), TaskScheduler.Default);

        viewModel.Shutdown();

        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Schon da. Und das Ende.");
    }

    [AvaloniaFact]
    public void A_window_nobody_said_anything_in_leaves_no_file()
    {
        var viewModel = CreateViewModel();
        File.Exists(viewModel.DocumentPath).ShouldBeTrue();

        viewModel.Shutdown();

        Directory.GetFiles(workspace, "dictated-*").ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task Closing_on_a_cleared_page_leaves_the_recording_and_what_was_said()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        capture.Emit(new byte[3200]);
        engines.Last!.Commit("Gesagt.");
        await PumpAsync();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        viewModel.ClearCommand.Execute(null);
        File.Exists(viewModel.DocumentPath).ShouldBeTrue("the window is still open, and somebody may have its path");

        viewModel.Shutdown();

        File.Exists(viewModel.DocumentPath).ShouldBeFalse();
        File.ReadAllText(Path.ChangeExtension(viewModel.DocumentPath, ".raw.md")).ShouldBe("Gesagt.");
        File.Exists(Path.ChangeExtension(viewModel.DocumentPath, ".wav")).ShouldBeTrue();
    }

    [AvaloniaFact]
    public void Closing_on_an_empty_page_keeps_what_another_program_has_written()
    {
        var viewModel = CreateViewModel();
        File.WriteAllText(viewModel.DocumentPath, "Von dort.");

        viewModel.Shutdown();

        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Von dort.");
    }

    [AvaloniaFact]
    public void Text_that_could_not_be_written_keeps_its_empty_file()
    {
        // All that is left to say that there was something.
        var viewModel = CreateViewModel();
        editor.Text = "Der Text.";
        File.SetAttributes(viewModel.DocumentPath, FileAttributes.ReadOnly);

        viewModel.Shutdown();

        File.Exists(viewModel.DocumentPath).ShouldBeTrue();
        File.SetAttributes(viewModel.DocumentPath, FileAttributes.Normal);
    }

    [AvaloniaFact]
    public void Closing_brings_back_a_deleted_file_when_there_is_text_for_it()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Der Text.";
        File.Delete(viewModel.DocumentPath);

        viewModel.Shutdown();

        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Der Text.");
    }

    [AvaloniaFact]
    public async Task A_stop_the_closing_window_has_overtaken_does_not_bring_the_empty_file_back()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var closing = new TaskCompletionSource();
        engines.Last!.StopGate = closing;
        engines.Last!.StopsOffTheUiThread = true;

        var stopping = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        _ = Task.Delay(50, TestContext.Current.CancellationToken).ContinueWith(_ => closing.SetResult(), TaskScheduler.Default);
        viewModel.Shutdown();
        await stopping;
        await PumpAsync();

        File.Exists(viewModel.DocumentPath).ShouldBeFalse();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_update_on_an_empty_page_leaves_no_file_unless_the_window_stays(bool restarts)
    {
        var viewModel = CreateViewModel();
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9";
        updates.ApplyResult = restarts;
        bool? there = null;
        updates.OnApply = () => there = File.Exists(viewModel.DocumentPath);
        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await PumpAsync();

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);

        there.ShouldBe(false);
        File.Exists(viewModel.DocumentPath).ShouldBe(!restarts);
    }

    [AvaloniaFact]
    public async Task An_update_keeps_the_file_that_has_text()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Der Text.";
        updates.Outcome = UpdateService.UpdateCheck.Available;
        updates.AvailableVersion = "0.9.9";
        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);
        await PumpAsync();

        await viewModel.UseVersionButtonCommand.ExecuteAsync(null);

        updates.Applied.ShouldBeTrue();
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Der Text.");
    }

    [AvaloniaFact]
    public async Task Closing_the_window_calls_off_a_running_edit()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Original.";
        var stopped = false;
        claude.AsyncBehaviour = (_, path) =>
        {
            File.WriteAllText(path, "Orig");
            return new TaskCompletionSource<CommandResult>().Task;
        };
        claude.OnCancelled = () => stopped = true;

        _ = TypeCommandAsync();
        await PumpAsync();
        viewModel.Shutdown();

        stopped.ShouldBeTrue();
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Original.");
    }

    [AvaloniaFact]
    public async Task A_command_on_its_own_does_not_ask_for_attention()
    {
        // Claude working costs money too, but it ends on its own; the flash is for the one
        // state only the user can end.
        var viewModel = CreateViewModel();

        await TypeCommandAsync();

        attention.Begins.ShouldBe(0);
        viewModel.WindowTitle.ShouldBe(Title);
    }

    [AvaloniaFact]
    public async Task A_command_in_the_middle_of_a_recording_pauses_the_attention_and_resumes_it()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        hotkeys.PressCommandKey();
        await PumpAsync();
        viewModel.IsCommanding.ShouldBeTrue();
        attention.Wanted.ShouldBeFalse();

        hotkeys.ReleaseCommandKey();
        await PumpAsync();
        viewModel.IsRecording.ShouldBeTrue();
        attention.Wanted.ShouldBeTrue();
    }

    // ---------------------------------------------------------------- raw dictation

    private string RawPath => viewModel!.DocumentPath[..^".md".Length] + ".raw.md";

    private async Task DictateAsync(MainViewModel viewModel, params string[] segments)
    {
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        foreach (var segment in segments)
            engines.Last!.Commit(segment);
        await PumpAsync();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
    }

    [AvaloniaFact]
    public async Task Raw_grows_with_each_segment_and_survives_a_command()
    {
        var viewModel = CreateViewModel();
        claude.FileContentAfterRun = "Anders.";

        await DictateAsync(viewModel, "Erster Satz.", "Zweiter Satz.");
        await TypeCommandAsync();

        editor.Text.ShouldBe("Anders.");
        File.ReadAllText(RawPath).ShouldBe("Erster Satz. Zweiter Satz.");
    }

    [AvaloniaFact]
    public async Task Raw_restores_the_dictation_after_two_commands_and_is_revertible()
    {
        var viewModel = CreateViewModel();
        await DictateAsync(viewModel, "Eins zwei.");
        claude.FileContentAfterRun = "A";
        await TypeCommandAsync();
        claude.FileContentAfterRun = "B";
        await TypeCommandAsync();

        viewModel.CanRestoreRaw.ShouldBeTrue();
        viewModel.RestoreRawCommand.Execute(null);

        editor.Text.ShouldBe("Eins zwei.");
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Eins zwei.");
        viewModel.CommandLog[0].CommandText.ShouldBe("Back to the original dictation");
        viewModel.CommandLog[0].Status.ShouldBe(CommandStatus.Succeeded);
        viewModel.CanRestoreRaw.ShouldBeFalse();

        viewModel.CanRevert.ShouldBeTrue();
        viewModel.RevertLastCommandCommand.Execute(null);

        editor.Text.ShouldBe("B");
        viewModel.CommandLog[0].Status.ShouldBe(CommandStatus.Reverted);
    }

    [AvaloniaFact]
    public async Task Raw_is_disabled_until_the_buffer_differs_from_what_was_said()
    {
        var viewModel = CreateViewModel();
        viewModel.CanRestoreRaw.ShouldBeFalse();

        await DictateAsync(viewModel, "Gesagt.");
        viewModel.CanRestoreRaw.ShouldBeFalse();

        editor.Text = "Gesagt. Getippt.";
        viewModel.CanRestoreRaw.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task Raw_is_not_offered_when_the_buffer_differs_only_by_take_separators()
    {
        // Raw joins takes with a paragraph break, the buffer with a space; that is not "no longer
        // what was said".
        var viewModel = CreateViewModel();

        await DictateAsync(viewModel, "eins");
        await DictateAsync(viewModel, "zwei");

        editor.Text.ShouldBe("eins zwei");
        File.ReadAllText(RawPath).ShouldBe("eins\n\nzwei");
        viewModel.CanRestoreRaw.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_raw_write_failure_warns_and_keeps_the_segment_in_the_buffer()
    {
        var viewModel = CreateViewModel();
        Directory.CreateDirectory(RawPath); // a directory where the raw file should go

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("eins");
        engines.Last.Commit("zwei");
        await PumpAsync();

        // Both segments are in the buffer: the failure costs the raw file, not the dictation,
        // and not the rest of the queue behind it.
        editor.Text.ShouldBe("eins zwei");
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("raw");

        // And the warning survives the end of the recording, which informs over the status line.
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        viewModel.IsRecording.ShouldBeFalse();
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("raw");
    }

    [AvaloniaFact]
    public async Task Raw_is_refused_while_recording_and_while_claude_works()
    {
        var viewModel = CreateViewModel();
        await DictateAsync(viewModel, "Gesagt.");
        editor.Text = "Anders.";

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        viewModel.CanRestoreRaw.ShouldBeFalse();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        var gate = new TaskCompletionSource<CommandResult>();
        claude.AsyncBehaviour = (_, _) => gate.Task;
        var running = TypeCommandAsync();
        await PumpAsync();
        viewModel.CanRestoreRaw.ShouldBeFalse();
        gate.SetResult(new CommandResult(true, "done", "{}", TimeSpan.FromSeconds(1)));
        await running;
    }

    [AvaloniaFact]
    public async Task A_command_in_the_middle_of_a_recording_does_not_split_the_take_but_a_new_recording_does()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("eins");
        await PumpAsync();

        hotkeys.PressCommandKey();
        await PumpAsync();
        capture.Emit(new byte[640]);
        hotkeys.ReleaseCommandKey();
        await PumpAsync();
        viewModel.IsRecording.ShouldBeTrue();

        engines.Last!.Commit("zwei");
        await PumpAsync();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await DictateAsync(viewModel, "drei");

        File.ReadAllText(RawPath).ShouldBe("eins zwei\n\ndrei");
    }

    // ---------------------------------------------------------------- the command field

    [AvaloniaFact]
    public async Task A_slash_command_sends_its_text_and_shows_its_name()
    {
        var viewModel = CreateViewModel();
        editor.Text = "erster satz";
        claude.FileContentAfterRun = "Erster Satz.";

        await TypeCommandAsync("/grammar but keep it lower case");

        claude.Calls.Single().Command.ShouldStartWith(ShippedCommands.Grammar.Text!);
        claude.Calls.Single().Command.ShouldContain("but keep it lower case");
        viewModel.CommandLog[0].CommandText.ShouldBe("/grammar but keep it lower case");
        viewModel.Composer.Text.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task An_unknown_slash_command_is_named_and_stays_in_the_field()
    {
        var viewModel = CreateViewModel();

        await TypeCommandAsync("/grandma please");

        claude.Calls.ShouldBeEmpty();
        viewModel.StatusMessage.ShouldContain("/grandma");
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.Composer.Text.ShouldBe("/grandma please");
    }

    [AvaloniaFact]
    public async Task A_skill_that_cannot_be_read_is_reported_and_nothing_runs()
    {
        skills.Commands.Add(new SlashCommand("gone", "Deleted a moment ago", Path: Path.Combine(workspace, "gone", "SKILL.md")));
        var viewModel = CreateViewModel();

        await TypeCommandAsync("/gone");

        claude.Calls.ShouldBeEmpty();
        viewModel.CommandLog.ShouldBeEmpty();
        viewModel.StatusMessage.ShouldContain("/gone could not be read");
        viewModel.IsCommanding.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_failed_command_comes_back_into_the_field()
    {
        var viewModel = CreateViewModel();
        claude.Behaviour = (_, _) => new CommandResult(false, "claude timed out after 180s", "", TimeSpan.FromSeconds(180));

        await TypeCommandAsync("/prompt");

        // The space keeps the menu closed: this is a command to run again, not one to look for.
        viewModel.Composer.Text.ShouldBe("/prompt ");
        viewModel.Composer.IsMenuOpen.ShouldBeFalse();
        viewModel.CanRevert.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_failed_command_does_not_overwrite_what_was_typed_since()
    {
        var viewModel = CreateViewModel();
        var gate = new TaskCompletionSource<CommandResult>();
        claude.AsyncBehaviour = (_, _) => gate.Task;

        var running = TypeCommandAsync("erster Versuch");
        await PumpAsync();
        viewModel.Composer.Text = "zweiter Gedanke";
        gate.SetResult(new CommandResult(false, "no", "", TimeSpan.Zero));
        await running;

        viewModel.Composer.Text.ShouldBe("zweiter Gedanke");
    }

    // ---------------------------------------------------------------- the edit card and undo

    [AvaloniaFact]
    public async Task The_edit_card_follows_a_spoken_command_from_listening_to_undo()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Erster Satz. Zweiter Satz.";
        claude.FileContentAfterRun = "Erster Satz.";
        var gate = new TaskCompletionSource<CommandResult>();
        claude.AsyncBehaviour = (_, _) => gate.Task;

        viewModel.PressCommandButton();
        await PumpAsync();
        viewModel.IsEditCardOpen.ShouldBeTrue();
        viewModel.CurrentEdit!.Status.ShouldBe(CommandStatus.Recording);
        viewModel.IsSpeakingCommand.ShouldBeTrue();
        viewModel.IsClaudeWorking.ShouldBeFalse();
        viewModel.CommandButtonText.ShouldBe("Release to run");

        capture.Emit(new byte[640]);
        viewModel.ReleaseCommandButton();
        await PumpAsync();
        viewModel.CurrentEdit.Headline.ShouldBe("Claude is editing");
        viewModel.IsSpeakingCommand.ShouldBeFalse();
        viewModel.IsClaudeWorking.ShouldBeTrue();
        viewModel.CanCopy.ShouldBeFalse();
        viewModel.IsEditCardExpiring.ShouldBeFalse();

        gate.SetResult(new CommandResult(true, "Zweiten Satz entfernt.", "{}", TimeSpan.FromSeconds(4)));
        await PumpAsync();
        viewModel.CurrentEdit.Headline.ShouldBe("Zweiten Satz entfernt.");
        viewModel.CurrentEdit!.IsNextUndo.ShouldBeTrue();
        viewModel.IsEditCardExpiring.ShouldBeTrue();

        viewModel.RevertLastCommandCommand.Execute(null);
        viewModel.IsEditCardOpen.ShouldBeFalse();
        editor.Text.ShouldBe("Erster Satz. Zweiter Satz.");
    }

    [AvaloniaFact]
    public async Task The_card_stays_while_the_pointer_is_on_it()
    {
        var viewModel = CreateViewModel();
        claude.FileContentAfterRun = "Anders.";
        await TypeCommandAsync();

        viewModel.HoldEditCard(true);
        viewModel.IsEditCardExpiring.ShouldBeFalse();
        viewModel.IsEditCardOpen.ShouldBeTrue();

        viewModel.HoldEditCard(false);
        viewModel.IsEditCardExpiring.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task The_card_stays_when_the_pointer_was_there_before_the_answer()
    {
        var viewModel = CreateViewModel();
        claude.FileContentAfterRun = "Anders.";
        viewModel.HoldEditCard(true);

        await TypeCommandAsync();
        viewModel.IsEditCardExpiring.ShouldBeFalse();

        // Coming back to the window with a click on the card is not a reason to take it away.
        viewModel.WindowActivated(false);
        viewModel.WindowActivated(true);
        viewModel.IsEditCardExpiring.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task The_time_to_undo_starts_when_somebody_is_looking()
    {
        var viewModel = CreateViewModel();
        claude.FileContentAfterRun = "Anders.";
        viewModel.WindowActivated(false);

        await TypeCommandAsync();
        viewModel.IsEditCardOpen.ShouldBeTrue();
        viewModel.IsEditCardExpiring.ShouldBeFalse();

        viewModel.WindowActivated(true);
        viewModel.IsEditCardExpiring.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task An_edit_called_off_leaves_the_text_and_gives_the_words_back()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Original.";
        claude.AsyncBehaviour = async (_, path) =>
        {
            // Half way through the file when it is stopped.
            File.WriteAllText(path, "Orig");
            await Task.Delay(Timeout.Infinite, TestContext.Current.CancellationToken);
            throw new InvalidOperationException("never reached");
        };

        var running = TypeCommandAsync("mach das kürzer");
        await PumpAsync();
        viewModel.IsClaudeWorking.ShouldBeTrue();
        await viewModel.CancelEditCommand.ExecuteAsync(null);
        await running;

        viewModel.IsCommanding.ShouldBeFalse();
        viewModel.IsEditCardOpen.ShouldBeFalse();
        viewModel.CommandLog[0].Status.ShouldBe(CommandStatus.Cancelled);
        viewModel.CanRevert.ShouldBeFalse();
        viewModel.Composer.Text.ShouldBe("mach das kürzer");
        editor.Text.ShouldBe("Original.");
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Original.");

        // And the next one is not born cancelled.
        claude.AsyncBehaviour = null;
        claude.FileContentAfterRun = "Kurz.";
        await TypeCommandAsync();
        editor.Text.ShouldBe("Kurz.");
    }

    [AvaloniaFact]
    public async Task A_command_can_be_called_off_while_the_recording_is_still_being_paused()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;

        var running = TypeCommandAsync("mach das kürzer");
        await PumpAsync();
        viewModel.IsEditCardOpen.ShouldBeTrue();
        viewModel.IsClaudeWorking.ShouldBeTrue();

        await viewModel.CancelEditCommand.ExecuteAsync(null);
        viewModel.IsEditCardOpen.ShouldBeFalse();

        pause.SetResult();
        await running;
        await PumpAsync();

        claude.Calls.ShouldBeEmpty();
        viewModel.CommandLog[0].Status.ShouldBe(CommandStatus.Cancelled);
        viewModel.Composer.Text.ShouldBe("mach das kürzer");
        viewModel.IsRecording.ShouldBeTrue();
        capture.IsCapturing.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_command_can_be_called_off_while_its_words_are_being_recognised()
    {
        var viewModel = CreateViewModel();
        engines.ClipGate = new TaskCompletionSource();

        viewModel.PressCommandButton();
        await PumpAsync();
        capture.Emit(new byte[640]);
        viewModel.ReleaseCommandButton();
        await PumpAsync();
        viewModel.CurrentEdit!.Status.ShouldBe(CommandStatus.Transcribing);

        await viewModel.CancelEditCommand.ExecuteAsync(null);
        await PumpAsync();

        claude.Calls.ShouldBeEmpty();
        viewModel.IsCommandActive.ShouldBeFalse();
        viewModel.IsEditCardOpen.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task What_is_said_while_the_recording_is_being_paused_is_part_of_the_command()
    {
        // The pause takes up to five seconds and the words are said in the first of them.
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;

        viewModel.PressCommandButton();
        viewModel.CurrentEdit!.Headline.ShouldStartWith("Listening");
        capture.Emit(new byte[640]);
        viewModel.ReleaseCommandButton();
        capture.IsCapturing.ShouldBeFalse();
        await PumpAsync();
        pause.SetResult();
        await PumpAsync();

        engines.ClipBytes.ShouldBe(640);
        claude.Calls.Count.ShouldBe(1);
    }

    [AvaloniaFact]
    public async Task A_command_spoken_right_after_stop_has_its_microphone_at_once()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;
        var stopping = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        capture.IsCapturing.ShouldBeFalse();

        viewModel.PressCommandButton();
        capture.IsCapturing.ShouldBeTrue();
        capture.Emit(new byte[640]);
        viewModel.ReleaseCommandButton();
        // Let go, so nobody is listening any more, whatever is still being waited for.
        viewModel.IsSpeakingCommand.ShouldBeFalse();
        viewModel.IsClaudeWorking.ShouldBeTrue();

        pause.SetResult();
        await stopping;
        await PumpAsync();

        engines.ClipBytes.ShouldBe(640);
        claude.Calls.Count.ShouldBe(1);
        viewModel.IsRecording.ShouldBeFalse();
        capture.IsCapturing.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Stopping_the_recording_under_a_spoken_command_leaves_it_the_microphone()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;

        viewModel.PressCommandButton();
        var stopping = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        capture.IsCapturing.ShouldBeTrue();
        capture.Emit(new byte[640]);
        pause.SetResult();
        await stopping;
        await PumpAsync();
        viewModel.ReleaseCommandButton();
        await PumpAsync();

        engines.ClipBytes.ShouldBe(640);
        viewModel.IsRecording.ShouldBeFalse();
        capture.IsCapturing.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_command_let_go_while_connecting_does_not_open_the_microphone_again()
    {
        var viewModel = CreateViewModel();
        var connecting = new TaskCompletionSource();
        engines.NextStart = connecting;
        engines.ClipGate = new TaskCompletionSource();
        var starting = viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        viewModel.PressCommandButton();
        capture.Emit(new byte[640]);
        viewModel.ReleaseCommandButton();
        connecting.SetResult();
        await starting;
        await PumpAsync();

        viewModel.CurrentEdit!.Status.ShouldBe(CommandStatus.Transcribing);
        capture.IsCapturing.ShouldBeFalse();
        engines.ClipBytes.ShouldBe(640);

        engines.ClipGate.SetResult();
        await PumpAsync();
        viewModel.IsRecording.ShouldBeTrue();
        capture.IsCapturing.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task Still_busy_is_over_when_the_command_is()
    {
        var viewModel = CreateViewModel();
        claude.AsyncBehaviour = (_, _) => new TaskCompletionSource<CommandResult>().Task;
        var running = TypeCommandAsync("eins");
        await PumpAsync();
        await viewModel.CopyCommand.ExecuteAsync(null);
        viewModel.IsWarning.ShouldBeTrue();

        await viewModel.CancelEditCommand.ExecuteAsync(null);
        await running;

        viewModel.IsWarning.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task The_undo_hotkey_waits_for_a_command_that_is_getting_ready()
    {
        var viewModel = CreateViewModel();
        editor.Text = "alt";
        claude.FileContentAfterRun = "neu";
        await TypeCommandAsync();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;
        var running = TypeCommandAsync();

        viewModel.RevertLastCommandCommand.Execute(null);

        editor.Text.ShouldBe("neu");
        viewModel.IsEditCardOpen.ShouldBeTrue();
        pause.SetResult();
        await running;
    }

    [AvaloniaFact]
    public void An_update_does_not_restart_over_a_text_that_is_not_in_the_file()
    {
        var viewModel = CreateViewModel();
        viewModel.UpdateVersion = "9.9.9";
        File.Delete(viewModel.DocumentPath);
        Directory.CreateDirectory(viewModel.DocumentPath);

        viewModel.UseVersionButtonCommand.Execute(null);

        viewModel.UpdateActivity.ShouldBe(UpdateActivity.None);
        viewModel.StatusMessage.ShouldContain("Not updated");
    }

    [AvaloniaFact]
    public async Task Text_typed_while_the_command_is_getting_ready_stays()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;

        var running = TypeCommandAsync("erster");
        viewModel.Composer.Text = "zweiter";
        pause.SetResult();
        await running;

        viewModel.Composer.Text.ShouldBe("zweiter");
    }

    [AvaloniaFact]
    public async Task A_command_typed_right_after_stop_waits_for_the_last_words()
    {
        // They arrived while Claude was already working on the file, and its edit then replaced them.
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;
        engines.Last.TextOnStop = "Das Ende.";
        var given = string.Empty;
        claude.Behaviour = (_, path) =>
        {
            given = File.ReadAllText(path);
            return new CommandResult(true, "ok", "", TimeSpan.Zero);
        };

        var stopping = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var running = TypeCommandAsync();
        await PumpAsync();
        pause.SetResult();
        await stopping;
        await running;

        given.ShouldBe("Das Ende.");
        editor.Text.ShouldBe("Das Ende.");
        viewModel.IsRecording.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_file_that_cannot_be_written_fails_the_command_and_frees_the_window()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Text.";
        // A directory in its place: a sync client's lock is not portable, this is.
        File.Delete(viewModel.DocumentPath);
        Directory.CreateDirectory(viewModel.DocumentPath);

        await TypeCommandAsync();

        claude.Calls.ShouldBeEmpty();
        viewModel.IsCommandActive.ShouldBeFalse();
        viewModel.CurrentEdit!.Headline.ShouldContain("could not be written");
        editor.IsReadOnly.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Stopping_while_the_recording_reconnects_leaves_the_microphone_closed()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var connecting = new TaskCompletionSource();
        engines.NextStart = connecting;
        var running = TypeCommandAsync();
        await PumpAsync();
        viewModel.IsRecording.ShouldBeTrue();

        var stopping = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        capture.IsCapturing.ShouldBeFalse();
        connecting.SetResult();
        await running;
        await stopping;

        viewModel.IsRecording.ShouldBeFalse();
        capture.IsCapturing.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_command_while_the_recording_reconnects_waits_for_what_was_said()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var connecting = new TaskCompletionSource();
        engines.NextStart = connecting;
        var first = TypeCommandAsync();
        await PumpAsync();
        capture.Emit(new byte[3200]);

        // Hung up on now, it would never send that.
        viewModel.PressCommandButton();
        await PumpAsync();
        viewModel.IsSpeakingCommand.ShouldBeTrue();
        engines.Created.ElementAt(1).Stopped.ShouldBeFalse();

        connecting.SetResult();
        await first;
        await PumpAsync();
        engines.Created.ElementAt(1).Stopped.ShouldBeTrue();
        viewModel.ReleaseCommandButton();
        await PumpAsync();
    }

    [AvaloniaFact]
    public async Task A_double_click_is_one_press()
    {
        var viewModel = CreateViewModel();
        viewModel.DoubleClick = TimeSpan.FromMinutes(1);
        var connecting = new TaskCompletionSource();
        engines.NextStart = connecting;

        var first = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        connecting.SetResult();
        await first;
        viewModel.IsListening.ShouldBeTrue();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        viewModel.IsRecording.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_command_called_off_while_it_connects_does_not_say_that_it_listens()
    {
        var viewModel = CreateViewModel();
        var connecting = new TaskCompletionSource();
        engines.NextStart = connecting;
        var starting = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        viewModel.PageHint.ShouldStartWith("Listening");
        var heard = new List<bool>();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(viewModel.IsListening))
                heard.Add(viewModel.IsListening);
        };

        var running = TypeCommandAsync();
        heard[^1].ShouldBeFalse();
        await viewModel.CancelEditCommand.ExecuteAsync(null);
        capture.IsCapturing.ShouldBeFalse();
        heard[^1].ShouldBeFalse();
        viewModel.PageHint.ShouldBe("Paused for a moment.");

        connecting.SetResult();
        await starting;
        await running;
        await PumpAsync();
        capture.IsCapturing.ShouldBeTrue();
        heard[^1].ShouldBeTrue();
        viewModel.PageHint.ShouldStartWith("Listening");
    }

    [AvaloniaFact]
    public async Task A_second_press_while_connecting_stops_it_again()
    {
        var viewModel = CreateViewModel();
        var connecting = new TaskCompletionSource();
        engines.NextStart = connecting;

        hotkeys.Trigger(HotkeyAction.ToggleRecording);
        hotkeys.Trigger(HotkeyAction.ToggleRecording);
        await PumpAsync();
        capture.IsCapturing.ShouldBeFalse();
        connecting.SetResult();
        await PumpAsync();

        engines.Created.Count.ShouldBe(1);
        engines.Last!.Stopped.ShouldBeTrue();
        viewModel.IsRecording.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_command_typed_while_connecting_pauses_the_recording_that_comes_up()
    {
        var viewModel = CreateViewModel();
        var connecting = new TaskCompletionSource();
        engines.NextStart = connecting;
        var micWhileClaudeRan = true;
        claude.Behaviour = (_, _) =>
        {
            micWhileClaudeRan = capture.IsCapturing;
            return new CommandResult(true, "ok", "", TimeSpan.Zero);
        };

        var starting = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var running = TypeCommandAsync();
        connecting.SetResult();
        await starting;
        await running;
        await PumpAsync();

        micWhileClaudeRan.ShouldBeFalse();
        viewModel.IsRecording.ShouldBeTrue();
        capture.IsCapturing.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_recording_in_the_middle_of_the_text_goes_on_there_after_a_command_that_changed_nothing()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Anfang. Ende.";
        editor.CaretOffset = "Anfang.".Length;
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Eins.");
        await PumpAsync();

        await TypeCommandAsync("was meinst du?");
        engines.Last!.Commit("Zwei.");
        await PumpAsync();

        editor.Text.ShouldBe("Anfang. Eins. Zwei. Ende.");
    }

    [AvaloniaFact]
    public async Task A_command_called_off_while_it_is_spoken_never_reaches_Claude()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        viewModel.PressCommandButton();
        await PumpAsync();
        capture.Emit(new byte[640]);
        await viewModel.CancelEditCommand.ExecuteAsync(null);
        viewModel.ReleaseCommandButton();
        await PumpAsync();

        claude.Calls.ShouldBeEmpty();
        viewModel.IsCommanding.ShouldBeFalse();
        viewModel.IsEditCardOpen.ShouldBeFalse();
        // The take it interrupted goes on.
        viewModel.IsRecording.ShouldBeTrue();
        capture.IsCapturing.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_spoken_command_that_failed_can_be_run_again_from_the_field()
    {
        var viewModel = CreateViewModel();
        claude.Behaviour = (_, _) => new CommandResult(false, "no", "", TimeSpan.Zero);

        viewModel.PressCommandButton();
        await PumpAsync();
        capture.Emit(new byte[640]);
        viewModel.ReleaseCommandButton();
        await PumpAsync();

        viewModel.Composer.Text.ShouldBe(claude.Calls.Single().Command);
    }

    [AvaloniaFact]
    public async Task Only_the_edit_that_undo_would_take_back_offers_it()
    {
        var viewModel = CreateViewModel();
        editor.Text = "null";
        claude.FileContentAfterRun = "eins";
        await TypeCommandAsync("eins");
        claude.FileContentAfterRun = "zwei";
        await TypeCommandAsync("zwei");
        await TypeCommandAsync("nichts");

        viewModel.CommandLog.Select(item => item.IsNextUndo).ShouldBe([false, true, false]);

        viewModel.ToggleHistoryCommand.Execute(null);
        viewModel.RevertLastCommandCommand.Execute(null);

        editor.Text.ShouldBe("eins");
        viewModel.CommandLog.Select(item => item.IsNextUndo).ShouldBe([false, false, true]);
        // What came of it is on the page, so the page is what is shown.
        viewModel.IsHistoryOpen.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Of_record_and_copy_the_next_step_is_the_one_that_stands_out()
    {
        var viewModel = CreateViewModel();
        viewModel.CanCopy.ShouldBeFalse();
        viewModel.IsCopyNext.ShouldBeFalse();
        viewModel.ShowsHistory.ShouldBeFalse();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Gesagt.");
        await PumpAsync();
        viewModel.CanCopy.ShouldBeTrue();
        viewModel.IsCopyNext.ShouldBeFalse();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await PumpAsync();
        viewModel.IsCopyNext.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task Undo_takes_back_the_edit_and_not_what_was_dictated_after_it()
    {
        var viewModel = CreateViewModel();
        await DictateAsync(viewModel, "ähm der erste Gedanke");
        claude.FileContentAfterRun = "Der erste Gedanke.";
        await TypeCommandAsync();
        await DictateAsync(viewModel, "Und der zweite.");
        editor.Text.ShouldBe("Der erste Gedanke. Und der zweite.");

        viewModel.RevertLastCommandCommand.Execute(null);

        editor.Text.ShouldBe("ähm der erste Gedanke Und der zweite.");
        File.ReadAllText(viewModel.DocumentPath).ShouldBe(editor.Text);
    }

    [AvaloniaFact]
    public async Task Undo_keeps_what_was_said_into_the_middle_of_the_edit()
    {
        var viewModel = CreateViewModel();
        editor.Text = "alt";
        claude.FileContentAfterRun = "Ganz neu geschrieben.";
        await TypeCommandAsync();
        editor.CaretOffset = "Ganz".Length;
        await DictateAsync(viewModel, "und gar");
        editor.Text.ShouldBe("Ganz und gar neu geschrieben.");

        viewModel.RevertLastCommandCommand.Execute(null);

        editor.Text.ShouldBe("alt und gar");
        viewModel.StatusMessage.ShouldContain("at the end");
    }

    [AvaloniaFact]
    public async Task Undo_reaches_past_a_command_that_failed()
    {
        // The failed one left a snapshot on the stack once, and the first press undid nothing.
        var viewModel = CreateViewModel();
        editor.Text = "Original.";
        claude.FileContentAfterRun = "Umgeschrieben.";
        await TypeCommandAsync("eins");
        claude.FileContentAfterRun = null;
        claude.Behaviour = (_, _) => new CommandResult(false, "no", "", TimeSpan.Zero);
        await TypeCommandAsync("zwei");

        viewModel.RevertLastCommandCommand.Execute(null);

        editor.Text.ShouldBe("Original.");
    }

    [AvaloniaFact]
    public async Task The_history_takes_over_from_the_card_and_leaves_for_a_recording()
    {
        var viewModel = CreateViewModel();
        claude.FileContentAfterRun = "Anders.";
        await TypeCommandAsync();

        viewModel.ToggleHistoryCommand.Execute(null);
        viewModel.IsHistoryOpen.ShouldBeTrue();
        viewModel.HasHistory.ShouldBeTrue();
        viewModel.IsEditCardOpen.ShouldBeFalse();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        viewModel.IsHistoryOpen.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Bringing_back_the_dictation_ends_the_empty_history_even_without_a_command()
    {
        // Typed over by hand, so nothing had been in the history until now.
        var viewModel = CreateViewModel();
        await DictateAsync(viewModel, "Gesagt.");
        editor.Text = "Getippt.";
        var noticed = false;
        viewModel.PropertyChanged += (_, e) => noticed |= e.PropertyName == nameof(MainViewModel.HasHistory);

        viewModel.RestoreRawCommand.Execute(null);

        editor.Text.ShouldBe("Gesagt.");
        noticed.ShouldBeTrue();
        viewModel.HasHistory.ShouldBeTrue();
    }

    // ---------------------------------------------------------------- copy

    [AvaloniaFact]
    public async Task Copy_says_that_the_text_was_spoken_unless_told_not_to()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Der Text.";

        await viewModel.CopyCommand.ExecuteAsync(null);
        editor.Clipboard.ShouldBe(CopyConfig.DefaultNote + "\n\nDer Text.");
        viewModel.CopyButtonText.ShouldBe("Copied");

        viewModel.CopiesNote = false;
        await viewModel.CopyCommand.ExecuteAsync(null);
        editor.Clipboard.ShouldBe("Der Text.");
        new ConfigStore(configStore.ConfigPath).Load().Copy.SpeechToTextNote.ShouldBeFalse();

        // On the clipboard only: the file is what was said.
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Der Text.");
    }

    [AvaloniaFact]
    public async Task Copying_nothing_leaves_the_clipboard_alone()
    {
        var viewModel = CreateViewModel();

        await viewModel.CopyCommand.ExecuteAsync(null);

        editor.Clipboard.ShouldBeNull();
        viewModel.StatusMessage.ShouldBe("Nothing to copy yet.");
    }

    // ---------------------------------------------------------------- herdr

    [AvaloniaFact]
    public async Task The_button_is_there_only_where_herdr_is()
    {
        var without = CreateViewModel();
        await without.HerdrSearch;
        without.HasHerdr.ShouldBeFalse();
        without.Shutdown();

        herdr.Installed = true;
        var with = CreateViewModel();
        await with.HerdrSearch;
        with.HasHerdr.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task An_edit_that_got_in_before_the_send_is_said()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Der Text.");
        await PumpAsync();
        var closing = new TaskCompletionSource();
        engines.Last!.StopGate = closing;
        claude.AsyncBehaviour = (_, _) => new TaskCompletionSource<CommandResult>().Task;

        var sending = viewModel.SendToHerdrCommand.ExecuteAsync(null);
        var command = TypeCommandAsync();
        closing.SetResult();
        await sending;

        herdr.Pasted.ShouldBeEmpty();
        viewModel.HerdrButtonText.ShouldBe("To herdr");
        viewModel.StatusMessage.ShouldBe("Not sent, because an edit started first. Press To herdr again when it is done.");
        viewModel.CancelEditCommand.Execute(null);
        await command;
    }

    [AvaloniaFact]
    public async Task After_the_text_the_user_goes_to_herdr_too()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Der Text.";
        var pastedBefore = -1;
        viewModel.ShowHerdr = _ =>
        {
            pastedBefore = herdr.Pasted.Count;
            return true;
        };

        await viewModel.SendToHerdrCommand.ExecuteAsync(null);

        pastedBefore.ShouldBe(1);
        viewModel.FooterText.ShouldBe("Sent to claude in order-service");
    }

    [AvaloniaFact]
    public async Task A_window_that_did_not_come_is_said()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Der Text.";
        viewModel.ShowHerdr = _ => false;

        await viewModel.SendToHerdrCommand.ExecuteAsync(null);

        viewModel.FooterText.ShouldBe("Sent to claude in order-service. Its window did not come to the front.");
    }

    /// <summary>Whoever has begun something else in the meantime would finish it in the input over there.</summary>
    [AvaloniaTheory]
    [InlineData("it did not arrive")]
    [InlineData("another window")]
    [InlineData("another window and back")]
    [InlineData("half a command")]
    [InlineData("a command")]
    [InlineData("a recording")]
    [InlineData("a recording that is still connecting")]
    [InlineData("more text")]
    public async Task Nobody_is_taken_to_herdr_who_is_not_waiting_for_it(string meanwhile)
    {
        var viewModel = CreateViewModel();
        editor.Text = "Der Text.";
        herdr.Result = new(meanwhile != "it did not arrive", "herdr says something");
        herdr.Gate = new();
        claude.AsyncBehaviour = (_, _) => new TaskCompletionSource<CommandResult>().Task;

        var sending = viewModel.SendToHerdrCommand.ExecuteAsync(null);
        switch (meanwhile)
        {
            case "another window":
                viewModel.WindowActivated(false);
                break;
            case "another window and back":
                viewModel.WindowActivated(false);
                viewModel.WindowActivated(true);
                break;
            case "half a command":
                viewModel.Composer.Text = "mach das";
                break;
            case "a command":
                _ = TypeCommandAsync();
                break;
            case "a recording":
                await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
                break;
            case "a recording that is still connecting":
                engines.NextStart = new();
                _ = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
                break;
            case "more text":
                editor.Type(" Und noch was.");
                break;
        }

        herdr.Gate.SetResult();
        await sending;

        herdrShown.ShouldBe(0);
        viewModel.CancelEditCommand.Execute(null);
        engines.NextStart?.TrySetResult();
    }

    /// <summary>It is mumblr that takes the user away from the card, so they have not seen it yet.</summary>
    [AvaloniaFact]
    public async Task The_undo_of_a_sent_page_waits_until_the_user_is_back()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Der Text.";

        await viewModel.SendToHerdrCommand.ExecuteAsync(null);

        herdrShown.ShouldBe(1);
        viewModel.IsEditCardOpen.ShouldBeTrue();
        viewModel.IsEditCardExpiring.ShouldBeFalse();
        viewModel.WindowActivated(false);
        viewModel.IsEditCardExpiring.ShouldBeFalse();
        viewModel.WindowActivated(true);
        viewModel.IsEditCardExpiring.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task Nothing_is_sent_after_the_window_was_closed()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Der Text.");
        await PumpAsync();
        var closing = new TaskCompletionSource();
        engines.Last!.StopGate = closing;
        engines.Last!.StopsOffTheUiThread = true;

        var sending = viewModel.SendToHerdrCommand.ExecuteAsync(null);
        // The last words arrive while the closing window waits for them.
        _ = Task.Delay(50, TestContext.Current.CancellationToken).ContinueWith(_ => closing.SetResult(), TaskScheduler.Default);
        viewModel.Shutdown();
        await sending;

        herdr.Pasted.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task Herdr_gets_what_copy_would_have_put_on_the_clipboard()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Der Text.";

        await viewModel.SendToHerdrCommand.ExecuteAsync(null);

        herdr.Pasted.ShouldBe([CopyConfig.DefaultNote + "\n\nDer Text."]);
        editor.Clipboard.ShouldBeNull();
        viewModel.HerdrButtonText.ShouldBe("Sent");
        viewModel.FooterText.ShouldBe("Sent to claude in order-service");

        editor.Text = "Der nächste.";
        viewModel.CopiesNote = false;
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        herdr.Pasted[^1].ShouldBe("Der nächste.");
    }

    [AvaloniaFact]
    public async Task What_was_sent_is_off_the_page_and_an_undo_away()
    {
        var viewModel = CreateViewModel();
        await DictateAsync(viewModel, "Der Text.");

        await viewModel.SendToHerdrCommand.ExecuteAsync(null);

        editor.Text.ShouldBeEmpty();
        viewModel.IsEditCardOpen.ShouldBeTrue();
        viewModel.CurrentEdit!.IsNextUndo.ShouldBeTrue();
        viewModel.CanRestoreRaw.ShouldBeFalse("the next dictation is an original of its own");

        viewModel.RevertLastCommandCommand.Execute(null);
        editor.Text.ShouldBe("Der Text.");
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Der Text.");
    }

    [AvaloniaFact]
    public async Task What_did_not_arrive_or_was_added_on_the_way_stays_on_the_page()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Der Text.";
        herdr.Result = new(false, "herdr is not running.");
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        editor.Text.ShouldBe("Der Text.");

        herdr.Result = new(true, "Sent to claude");
        herdr.Gate = new();
        var sending = viewModel.SendToHerdrCommand.ExecuteAsync(null);
        editor.Type(" Und noch was.");
        herdr.Gate.SetResult();
        await sending;

        editor.Text.ShouldBe("Der Text. Und noch was.");
        viewModel.CommandLog.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task Pressed_during_a_take_it_ends_the_take_and_sends_the_last_words_too()
    {
        var viewModel = CreateViewModel();
        viewModel.CopiesNote = false;
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Der Anfang");
        await PumpAsync();
        var closing = new TaskCompletionSource();
        engines.Last!.StopGate = closing;

        var sending = viewModel.SendToHerdrCommand.ExecuteAsync(null);
        await PumpAsync();
        viewModel.HerdrButtonText.ShouldBe("Writing\u2026");
        herdr.Pasted.ShouldBeEmpty();

        engines.Last!.Commit("und der Schluss.");
        closing.SetResult();
        await sending;

        viewModel.IsRecording.ShouldBeFalse();
        herdr.Pasted.ShouldBe(["Der Anfang und der Schluss."]);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Where_it_goes_is_asked_while_the_last_words_are_on_their_way(bool userWasAway)
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Der Text.");
        await PumpAsync();
        var closing = new TaskCompletionSource();
        engines.Last!.StopGate = closing;

        var sending = viewModel.SendToHerdrCommand.ExecuteAsync(null);
        await PumpAsync();
        herdr.Found.Count.ShouldBe(1);
        herdr.Targets.ShouldBeEmpty();

        // Over there it takes one key to be in another pane.
        if (userWasAway)
        {
            viewModel.WindowActivated(false);
            viewModel.WindowActivated(true);
        }

        closing.SetResult();
        await sending;

        herdr.Targets.ShouldBe([userWasAway ? null : herdr.Found[0]]);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_last_words_do_not_go_out_before_it_is_known_where_to(bool userLeaves)
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Der Text.");
        await PumpAsync();
        herdr.LookGate = new();

        var sending = viewModel.SendToHerdrCommand.ExecuteAsync(null);
        await PumpAsync();
        viewModel.IsRecording.ShouldBeFalse();
        viewModel.HerdrButtonText.ShouldBe("Sending\u2026");
        herdr.Targets.ShouldBeEmpty();

        if (userLeaves)
            viewModel.WindowActivated(false);

        herdr.LookGate.SetResult();
        await sending;

        herdr.Targets.ShouldBe([userLeaves ? null : herdr.Found[0]]);
    }

    [AvaloniaFact]
    public async Task What_is_on_its_way_stays_so_when_the_next_take_begins()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Der Text.";
        herdr.Gate = new();
        var sending = viewModel.SendToHerdrCommand.ExecuteAsync(null);
        await PumpAsync();

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        viewModel.IsRecording.ShouldBeTrue();
        viewModel.HerdrButtonText.ShouldBe("Sending\u2026");
        herdr.Gate.SetResult();
        await sending;
    }

    [AvaloniaFact]
    public async Task A_take_that_broke_is_not_sent_with_its_end_missing()
    {
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Der Anfang");
        engines.Last!.Fail(new IOException("connection lost"));
        await PumpAsync();

        await viewModel.SendToHerdrCommand.ExecuteAsync(null);

        herdr.Pasted.ShouldBeEmpty();
        viewModel.IsRecording.ShouldBeFalse();
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("connection lost");
        viewModel.StatusMessage.ShouldEndWith("Not sent to herdr.");

        // Pressed again, it is on its way after all. That something is missing in it is still so.
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);

        herdr.Pasted.ShouldHaveSingleItem().ShouldEndWith("Der Anfang");
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("connection lost");
        viewModel.StatusMessage.ShouldNotContain("Not sent");
    }

    [AvaloniaFact]
    public async Task What_kept_it_from_arriving_stands_until_the_next_one_does()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Der Text.";
        herdr.Result = new(false, "herdr is not running.");

        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldBe("herdr is not running.");
        viewModel.HerdrButtonText.ShouldBe("To herdr");

        herdr.Result = new(true, "Sent to claude");
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        viewModel.IsWarning.ShouldBeFalse();

        // Somebody else's warning is not answered by that.
        editor.Text = "Mehr.";
        File.Delete(viewModel.DocumentPath);
        Directory.CreateDirectory(viewModel.DocumentPath);
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("could not be written");
        Directory.Delete(viewModel.DocumentPath);
    }

    [AvaloniaFact]
    public async Task It_is_sent_once_however_often_it_is_pressed()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Der Text.";
        herdr.Gate = new();

        var first = viewModel.SendToHerdrCommand.ExecuteAsync(null);
        viewModel.CanSendToHerdr.ShouldBeFalse();
        var second = viewModel.SendToHerdrCommand.ExecuteAsync(null);
        herdr.Gate.SetResult();
        await Task.WhenAll(first, second);

        herdr.Pasted.Count.ShouldBe(1);
    }

    // ---------------------------------------------------------------- clear, pin, the file

    [AvaloniaFact]
    public async Task Clear_empties_the_page_and_one_undo_brings_it_back()
    {
        var viewModel = CreateViewModel();
        viewModel.CanClear.ShouldBeFalse();
        await DictateAsync(viewModel, "Erster Gedanke.");
        viewModel.CanClear.ShouldBeTrue();

        viewModel.ClearCommand.Execute(null);

        editor.Text.ShouldBeEmpty();
        File.ReadAllText(viewModel.DocumentPath).ShouldBeEmpty();
        viewModel.CanClear.ShouldBeFalse();
        viewModel.IsEditCardOpen.ShouldBeTrue();
        viewModel.CurrentEdit!.IsNextUndo.ShouldBeTrue();
        // A new page has a new original.
        viewModel.CanRestoreRaw.ShouldBeFalse();

        viewModel.RevertLastCommandCommand.Execute(null);

        editor.Text.ShouldBe("Erster Gedanke.");
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Erster Gedanke.");
        viewModel.CanRestoreRaw.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task What_was_said_after_a_clear_is_a_page_of_its_own_and_survives_its_undo()
    {
        var viewModel = CreateViewModel();
        await DictateAsync(viewModel, "Erster Gedanke.");
        viewModel.ClearCommand.Execute(null);
        await DictateAsync(viewModel, "Zweiter.");

        editor.Text.ShouldBe("Zweiter.");
        editor.Text = "Getippt.";
        viewModel.RestoreRawCommand.Execute(null);
        editor.Text.ShouldBe("Zweiter.");
        viewModel.RevertLastCommandCommand.Execute(null);
        editor.Text = "Zweiter.";

        viewModel.RevertLastCommandCommand.Execute(null);

        editor.Text.ShouldBe("Erster Gedanke.\n\nZweiter.");
        viewModel.CanRestoreRaw.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Nobody_clears_a_page_somebody_is_writing_on()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Text";
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        viewModel.CanClear.ShouldBeFalse();
        viewModel.ClearCommand.Execute(null);

        editor.Text.ShouldBe("Text");
    }

    [AvaloniaFact]
    public void The_pin_is_remembered_but_does_not_reach_into_an_open_window()
    {
        var viewModel = CreateViewModel();
        viewModel.IsPinned.ShouldBeFalse();

        viewModel.TogglePinCommand.Execute(null);
        viewModel.IsPinned.ShouldBeTrue();
        new ConfigStore(configStore.ConfigPath).Load().AlwaysOnTop.ShouldBeTrue();

        AnotherWindowWrites(c => c.AlwaysOnTop = false);
        viewModel.OnConfigFileChanged();
        viewModel.IsPinned.ShouldBeTrue();
        viewModel.Shutdown();

        AnotherWindowWrites(c => c.AlwaysOnTop = true);
        CreateViewModel().IsPinned.ShouldBeTrue();
    }

    [AvaloniaFact]
    public void The_file_is_opened_as_it_is_on_the_page()
    {
        var viewModel = CreateViewModel();
        string? opened = null;
        viewModel.OpenFile = path =>
        {
            opened = File.ReadAllText(path);
            return null;
        };
        editor.Text = "Noch nicht gespeichert.";

        viewModel.OpenDictationCommand.Execute(null);
        opened.ShouldBe("Noch nicht gespeichert.");

        viewModel.OpenFile = _ => throw new InvalidOperationException("no application for .md");
        viewModel.OpenDictationCommand.Execute(null);
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("no application for .md");
    }

    [AvaloniaFact]
    public void An_edit_in_another_program_is_on_the_page_when_the_window_is_back()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Eins. Zwei.";
        viewModel.OpenFile = _ => null;
        viewModel.OpenDictationCommand.Execute(null);

        File.WriteAllText(viewModel.DocumentPath, "Eins. Zwei, und drei.");
        viewModel.CatchUpWithFile();

        editor.Text.ShouldBe("Eins. Zwei, und drei.");
        viewModel.CommandLog.ShouldHaveSingleItem().Headline.ShouldBe("Took the change over from the file.");

        // Coming back again finds nothing new.
        viewModel.CatchUpWithFile();
        viewModel.CommandLog.Count.ShouldBe(1);

        viewModel.RevertLastCommandCommand.Execute(null);
        editor.Text.ShouldBe("Eins. Zwei.");
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Eins. Zwei.");
    }

    [AvaloniaFact]
    public async Task What_was_said_in_the_meantime_and_what_was_changed_over_there_are_both_kept()
    {
        // The window never came to the front: the hotkey started this take from the other editor.
        var viewModel = CreateViewModel();
        await DictateAsync(viewModel, "Eins. Zwei.");
        File.WriteAllText(viewModel.DocumentPath, "EINS. Zwei.");

        await DictateAsync(viewModel, "Drei.");

        editor.Text.ShouldBe("EINS. Zwei. Drei.");
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("EINS. Zwei. Drei.");
    }

    [AvaloniaFact]
    public void Where_both_changed_the_same_words_the_page_wins_and_undo_has_the_other()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Das Wort.";
        viewModel.OpenFile = _ => null;
        viewModel.OpenDictationCommand.Execute(null);

        editor.Text = "Das hier.";
        File.WriteAllText(viewModel.DocumentPath, "Das dort.");
        viewModel.CatchUpWithFile();

        editor.Text.ShouldBe("Das hier.");
        viewModel.RevertLastCommandCommand.Execute(null);
        editor.Text.ShouldBe("Das dort.");
    }

    [AvaloniaFact]
    public async Task What_a_failed_claude_left_in_the_file_is_not_taken_for_somebody_s_edit()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Mein Text.";
        claude.FileContentAfterRun = "Halb fertig";
        claude.Behaviour = (_, _) => new CommandResult(false, "It broke.", "", TimeSpan.FromSeconds(1));

        await TypeCommandAsync();
        viewModel.CatchUpWithFile();

        editor.Text.ShouldBe("Mein Text.");
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Mein Text.");
        viewModel.CommandLog.ShouldHaveSingleItem();
    }

    [AvaloniaFact]
    public async Task The_card_offers_no_undo_once_something_else_would_be_undone()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Mein Text.";
        claude.FileContentAfterRun = "Claudes Text.";
        await TypeCommandAsync();
        viewModel.CurrentEdit!.IsNextUndo.ShouldBeTrue();

        File.WriteAllText(viewModel.DocumentPath, "Claudes Text. Und meiner.");
        viewModel.CatchUpWithFile();
        viewModel.CurrentEdit!.IsNextUndo.ShouldBeFalse();

        viewModel.RevertLastCommandCommand.Execute(null);
        editor.Text.ShouldBe("Claudes Text.");
        viewModel.CurrentEdit!.IsNextUndo.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_change_found_on_the_way_to_claude_stands_below_what_claude_did()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Eins.";
        viewModel.OpenFile = _ => null;
        viewModel.OpenDictationCommand.Execute(null);
        File.WriteAllText(viewModel.DocumentPath, "Eins. Zwei.");
        claude.FileContentAfterRun = "Eins und zwei.";

        await TypeCommandAsync("zusammenfassen");

        viewModel.CommandLog.Select(item => item.CommandText).ShouldBe(["zusammenfassen", "Changed in another program"]);
        viewModel.CommandLog[0].IsNextUndo.ShouldBeTrue();
        viewModel.RevertLastCommandCommand.Execute(null);
        editor.Text.ShouldBe("Eins. Zwei.");
        viewModel.CommandLog[1].IsNextUndo.ShouldBeTrue();
    }

    [AvaloniaFact]
    public void The_same_words_on_both_sides_are_there_once()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Eins.";
        viewModel.OpenFile = _ => null;
        viewModel.OpenDictationCommand.Execute(null);

        editor.Text = "Eins. Zwei.";
        File.WriteAllText(viewModel.DocumentPath, "Eins. Zwei.");
        viewModel.CatchUpWithFile();

        editor.Text.ShouldBe("Eins. Zwei.");
        viewModel.CommandLog.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task Two_changes_that_do_not_fit_together_are_still_on_the_screen_after_copy()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Das Wort.";
        viewModel.OpenFile = _ => null;
        viewModel.OpenDictationCommand.Execute(null);
        editor.Text = "Das hier.";
        File.WriteAllText(viewModel.DocumentPath, "Das dort.");

        await viewModel.CopyCommand.ExecuteAsync(null);

        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("could not be put together");
        editor.Clipboard.ShouldEndWith("Das hier.");

        // Followed, and with that answered.
        viewModel.RevertLastCommandCommand.Execute(null);
        editor.Text.ShouldBe("Das dort.");
        viewModel.IsWarning.ShouldBeFalse();
    }

    [AvaloniaFact]
    public void A_text_begun_over_there_on_a_cleared_page_does_not_run_into_the_one_that_comes_back()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Hier.";
        viewModel.ClearCommand.Execute(null);
        File.WriteAllText(viewModel.DocumentPath, "Dort.");

        viewModel.RevertLastCommandCommand.Execute(null);

        editor.Text.ShouldBe("Dort.\n\nHier.");
    }

    [AvaloniaFact]
    public async Task An_undo_that_takes_typed_words_along_says_so_beside_the_spoken_ones()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Das Haus steht.";
        claude.FileContentAfterRun = "Das Gebäude ragt empor.";
        await TypeCommandAsync();
        editor.Text = "Das Gebäude ragt hoch empor.";
        await DictateAsync(viewModel, "Gesagt.");

        viewModel.RevertLastCommandCommand.Execute(null);

        editor.Text.ShouldBe("Das Haus steht. Gesagt.");
        const string note = "What you said since is at the end. What you typed since went with it; Ctrl+Z brings it back.";
        viewModel.FooterText.ShouldEndWith(note);
        viewModel.CommandLog[0].Headline.ShouldEndWith(note);
    }

    [AvaloniaFact]
    public async Task A_heading_typed_above_and_words_said_below_an_edit_survive_its_undo()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Das Haus steht.";
        claude.FileContentAfterRun = "Das Gebäude steht.";
        await TypeCommandAsync();
        editor.Text = "Titel\n\n" + editor.Text;
        await DictateAsync(viewModel, "Gesagt.");

        viewModel.RevertLastCommandCommand.Execute(null);

        editor.Text.ShouldBe("Titel\n\nDas Haus steht. Gesagt.");
    }

    [AvaloniaFact]
    public async Task What_is_said_next_goes_on_where_it_was_when_the_change_was_elsewhere()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Eins.\n\nZwei.";
        editor.CaretOffset = 5;
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Noch eins.");
        await PumpAsync();
        await viewModel.CopyCommand.ExecuteAsync(null);

        File.WriteAllText(viewModel.DocumentPath, "Vorweg. Eins. Noch eins.\n\nZwei.");
        viewModel.CatchUpWithFile();
        engines.Last!.Commit("Und noch eins.");
        await PumpAsync();

        editor.Text.ShouldBe("Vorweg. Eins. Noch eins. Und noch eins.\n\nZwei.");
    }

    [AvaloniaFact]
    public async Task Half_an_edit_that_could_not_be_written_over_is_never_taken_for_a_change()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Mein Text.";
        var aside = viewModel.DocumentPath + ".aside";
        claude.Behaviour = (_, path) =>
        {
            // Nothing can be written there now, on any platform.
            File.Move(path, aside);
            Directory.CreateDirectory(path);
            return new CommandResult(false, "It broke.", "", TimeSpan.FromSeconds(1));
        };
        await TypeCommandAsync();
        viewModel.IsWarning.ShouldBeTrue();

        Directory.Delete(viewModel.DocumentPath);
        File.Delete(aside);
        File.WriteAllText(viewModel.DocumentPath, "Halb fertig");
        viewModel.CatchUpWithFile();
        editor.Text.ShouldBe("Mein Text.");

        await viewModel.CopyCommand.ExecuteAsync(null);
        File.ReadAllText(viewModel.DocumentPath).ShouldBe("Mein Text.");

        // And from here on a change is a change again.
        File.WriteAllText(viewModel.DocumentPath, "Mein Text, neu.");
        viewModel.CatchUpWithFile();
        editor.Text.ShouldBe("Mein Text, neu.");
    }

    /// <summary>
    /// Everything that changes the page, in any order. Each step puts in words of its own, so one that is
    /// there twice was doubled by the way the steps were put together.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task In_whatever_order_the_page_changes_undo_takes_back_the_row_that_offers_it(int seed)
    {
        var random = new Random(seed);
        var viewModel = CreateViewModel();
        var word = 0;
        var steps = new List<string>();

        for (var step = 0; step < 150; step++)
        {
            var action = random.Next(9);
            steps.Add(action.ToString());
            switch (action)
            {
                case 0:
                    await DictateAsync(viewModel, $"gesagt{++word}.");
                    break;
                case 1:
                    editor.Text = editor.Text.Insert(random.Next(2) * editor.Text.Length, $" getippt{++word}. ");
                    break;
                case 2:
                    var file = File.ReadAllText(viewModel.DocumentPath);
                    File.WriteAllText(viewModel.DocumentPath, file.Insert(random.Next(2) * file.Length, $" fremd{++word}. "));
                    break;
                case 3:
                    viewModel.CatchUpWithFile();
                    break;
                case 4:
                    viewModel.ClearCommand.Execute(null);
                    break;
                case 5:
                    claude.FileContentAfterRun = $"Claude{++word}.";
                    await TypeCommandAsync($"befehl{word}");
                    break;
                case 6:
                    viewModel.RestoreRawCommand.Execute(null);
                    break;
                case 7:
                    await viewModel.CopyCommand.ExecuteAsync(null);
                    File.ReadAllText(viewModel.DocumentPath).ShouldBe(editor.Text);
                    break;
                default:
                    var offered = viewModel.CommandLog.SingleOrDefault(item => item.IsNextUndo);
                    (offered is not null).ShouldBe(viewModel.CanRevert);
                    viewModel.RevertLastCommandCommand.Execute(null);
                    offered?.Status.ShouldBe(CommandStatus.Reverted, string.Join(" ", steps));
                    break;
            }

            // The original brings back what was said, also beside a copy of it that an edit kept. Those are
            // not counted.
            foreach (var once in editor.Text.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Where(w => !w.StartsWith("gesagt")).GroupBy(w => w))
                once.Count().ShouldBe(1, $"{once.Key} after {string.Join(" ", steps)}");
        }
    }

    [AvaloniaFact]
    public async Task Claude_starts_from_what_was_changed_in_the_other_program()
    {
        var viewModel = CreateViewModel();
        editor.Text = "Alt.";
        viewModel.OpenFile = _ => null;
        viewModel.OpenDictationCommand.Execute(null);
        File.WriteAllText(viewModel.DocumentPath, "Neu.");
        string? seen = null;
        claude.Behaviour = (_, path) =>
        {
            seen = File.ReadAllText(path);
            return new CommandResult(true, "Nothing.", "", TimeSpan.FromSeconds(1));
        };

        await TypeCommandAsync();

        seen.ShouldBe("Neu.");
        editor.Text.ShouldBe("Neu.");
    }

    // ---------------------------------------------------------------- what the window says

    [AvaloniaFact]
    public void A_warning_is_never_in_the_footer_and_goes_when_dismissed()
    {
        devices.Devices.Clear();
        var viewModel = CreateViewModel();

        viewModel.IsWarning.ShouldBeTrue();
        viewModel.FooterText.ShouldBe(Path.GetFileName(viewModel.DocumentPath));

        viewModel.DismissWarningCommand.Execute(null);
        viewModel.IsWarning.ShouldBeFalse();
    }

    [AvaloniaFact]
    public void Opening_the_picker_finds_a_microphone_that_was_plugged_in_since()
    {
        var viewModel = CreateViewModel();
        devices.Devices.Add(new Mumblr.Core.Audio.AudioDeviceInfo("dev-2", "Headset"));

        viewModel.RescanDevices();

        viewModel.Devices.Select(d => d.Id).ShouldBe(["dev-1", "dev-2"]);
        viewModel.SelectedDevice!.Id.ShouldBe("dev-1");
        viewModel.IsWarning.ShouldBeFalse();
    }

    [AvaloniaFact]
    public void A_config_that_was_repaired_takes_its_warning_with_it()
    {
        File.WriteAllText(configStore.ConfigPath, "{ this is not json");
        var viewModel = CreateViewModel();
        viewModel.StatusMessage.ShouldContain("could not be read");

        File.WriteAllText(configStore.ConfigPath, """{"microphoneDeviceId":"dev-1","hotkeys":{"enabled":false}}""");
        viewModel.OnConfigFileChanged();

        viewModel.IsWarning.ShouldBeFalse();
        viewModel.SelectedDevice!.Id.ShouldBe("dev-1");
    }

    [Theory]
    [InlineData("auto", "Any language")]
    [InlineData("de", "German")]
    [InlineData("en", "English")]
    [InlineData("xq", "xq")]
    [InlineData("not a code", "not a code")]
    [InlineData(null, "")]
    public void A_language_code_reads_as_a_word(string? code, string expected) => Converters.NameOf(code).ShouldBe(expected);

    [Theory]
    [InlineData("Microphone (NVIDIA Broadcast)", "NVIDIA Broadcast")]
    [InlineData("Headset (Jabra (2nd gen))", "Jabra (2nd gen)")]
    [InlineData("Yeti", "Yeti")]
    [InlineData("Line ()", "Line ()")]
    [InlineData("(odd)", "(odd)")]
    [InlineData(null, "")]
    public void A_closed_picker_shows_the_part_of_the_name_that_tells(string? device, string expected) =>
        Converters.ShortNameOf(device).ShouldBe(expected);

    // ---------------------------------------------------------------- language picker

    [AvaloniaFact]
    public void The_language_picker_offers_auto_and_the_configured_codes()
    {
        var viewModel = CreateViewModel();

        viewModel.Languages.ShouldBe(["auto", "de", "en"]);
        viewModel.SelectedLanguage.ShouldBe("auto");
    }

    [AvaloniaFact]
    public async Task Picking_a_language_persists_and_reaches_the_next_session()
    {
        var viewModel = CreateViewModel();

        viewModel.SelectedLanguage = "de";

        new ConfigStore(configStore.ConfigPath).Load().Stt.LanguageCode.ShouldBe("de");

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Options!.LanguageCode.ShouldBe("de");
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        viewModel.SelectedLanguage = "auto";

        new ConfigStore(configStore.ConfigPath).Load().Stt.LanguageCode.ShouldBeNull();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Options!.LanguageCode.ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task A_language_picked_during_a_recording_applies_to_the_next_session()
    {
        // A running websocket has its language already; the picker is disabled in the window
        // while recording, and a change that gets through anyway waits for the next session.
        var viewModel = CreateViewModel();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var running = engines.Last!;

        viewModel.SelectedLanguage = "en";

        running.Options!.LanguageCode.ShouldBeNull();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Options!.LanguageCode.ShouldBe("en");
    }

    [AvaloniaFact]
    public void The_language_picker_treats_any_casing_of_auto_as_auto()
    {
        config.Stt.LanguageCode = "AUTO";
        configStore.Save(config);

        var viewModel = CreateViewModel();

        Converters.NameOf(viewModel.SelectedLanguage).ShouldBe("Any language");
        Mumblr.Core.Stt.SttSessionOptionsFactory.ForRecording(configStore.Load(), SttMode.Realtime)
            .LanguageCode.ShouldBeNull();
    }

    [AvaloniaFact]
    public void A_null_language_list_in_the_config_does_not_stop_the_app()
    {
        config.Stt.Languages = null!;
        configStore.Save(config);

        var viewModel = CreateViewModel();

        viewModel.Languages.ShouldBe(["auto", "de", "en"]);
    }

    [AvaloniaFact]
    public void A_config_save_failure_on_a_device_change_warns_instead_of_crashing()
    {
        devices.Devices.Add(new Mumblr.Core.Audio.AudioDeviceInfo("dev-2", "Webcam"));
        var viewModel = CreateViewModel();
        MakeConfigUnwritable();

        viewModel.SelectedDevice = viewModel.Devices.Single(device => device.Id == "dev-2");

        viewModel.SelectedDevice!.Id.ShouldBe("dev-2");
        viewModel.IsWarning.ShouldBeTrue();
        viewModel.StatusMessage.ShouldContain("settings file could not be saved");
    }

    [AvaloniaFact]
    public void An_unknown_configured_code_is_offered_as_is()
    {
        config.Stt.LanguageCode = "fr";
        configStore.Save(config);

        var viewModel = CreateViewModel();

        viewModel.Languages.ShouldBe(["auto", "de", "en", "fr"]);
        viewModel.SelectedLanguage.ShouldBe("fr");
    }

    [AvaloniaFact]
    public void A_config_reload_re_reads_the_picker()
    {
        var viewModel = CreateViewModel();

        AnotherWindowWrites(c =>
        {
            c.Stt.LanguageCode = "en";
            c.Stt.Languages = ["de", "en", "fr"];
        });
        viewModel.OnConfigFileChanged();

        viewModel.Languages.ShouldBe(["auto", "de", "en", "fr"]);
        viewModel.SelectedLanguage.ShouldBe("en");
    }

    public void Dispose()
    {
        // The WAV file stays open for the whole session, so the view model has to go first:
        // Windows refuses to delete a directory that still holds an open handle.
        viewModel?.Shutdown();

        // One test clears both key variables process-wide; the class constructor only restores the
        // primary one, and the next class to run would inherit the hole.
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, null);
        Environment.SetEnvironmentVariable(ApiKeyProvider.FallbackVariable, null);

        TestDirectories.Delete(workspace);
    }
}
