using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Mumblr.App.ViewModels;
using Mumblr.App.Views;
using Mumblr.Core.Commands;
using Mumblr.Core.Config;
using Mumblr.Core.Stt;

namespace Mumblr.App.Tests;

/// <summary>
/// The real window against the real view model. The view model tests set properties directly;
/// these go through what the controls are bound to.
/// </summary>
[Collection(ApiKeyCollection.Name)]
public sealed class MainWindowTests : IDisposable
{
    private readonly string workspace = Path.Combine(Path.GetTempPath(), $"mumblr-window-{Guid.NewGuid():N}");
    private readonly FakeDeviceEnumerator devices = new();
    private readonly FakeCapture capture = new();
    private readonly FakeHotkeyService hotkeys = new();
    private readonly FakeSttEngineFactory engines = new();
    private readonly FakeClaudeRunner claude = new();
    private readonly FakeUpdateService updates = new();
    private readonly ConfigStore configStore;
    private MainWindow? window;
    private MainViewModel? viewModel;

    public MainWindowTests()
    {
        Directory.CreateDirectory(workspace);
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, "test-key");
        configStore = new ConfigStore(Path.Combine(workspace, "config.json"));
        var config = configStore.Load();
        config.MicrophoneDeviceId = "dev-1";
        // A first run writes the chords off; these tests press them.
        config.Hotkeys.Enabled = true;
        configStore.Save(config);
    }

    private (MainWindow Window, MainViewModel ViewModel) Open()
    {
        window = new MainWindow();
        viewModel = new MainViewModel(
            workspace, window, configStore, devices, capture, hotkeys, claude, engines, updates,
            skills: new FakeSkills(),
            fileWatcherFactory: (_, _, _) => new NoWatcher());
        window.DataContext = viewModel;
        window.Show();
        viewModel.Initialize();
        return (window, viewModel);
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
    public void Hotkeys_that_are_on_are_seen_and_one_click_from_off()
    {
        var (window, viewModel) = Open();
        var button = window.FindControl<Button>("HotkeySwitch")!;
        button.IsVisible.ShouldBeTrue();
        viewModel.HotkeyMenuText.ShouldBe("Turn global hotkeys off");

        button.Command!.Execute(null);

        viewModel.HotkeysEnabled.ShouldBeFalse();
        hotkeys.Stops.ShouldBe(1);
        // Off is the ordinary state; from here on the menu is the way back.
        button.IsVisible.ShouldBeFalse();
        viewModel.HotkeyMenuText.ShouldBe("Turn global hotkeys on");

        viewModel.ToggleHotkeysCommand.Execute(null);

        hotkeys.Started.ShouldNotBeNull();
        button.IsVisible.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task The_switch_is_disabled_while_a_command_is_starting()
    {
        var (window, viewModel) = Open();
        var button = window.FindControl<Button>("HotkeySwitch")!;
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var pause = new TaskCompletionSource();
        engines.Last!.StopGate = pause;

        hotkeys.PressCommandKey();
        await PumpAsync();

        // IsCommanding is still false here; the command's CanExecute is what the button follows.
        viewModel.IsCommanding.ShouldBeFalse();
        button.IsEffectivelyEnabled.ShouldBeFalse();

        pause.SetResult();
        hotkeys.ReleaseCommandKey();
        await PumpAsync();

        button.IsEffectivelyEnabled.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task The_window_title_carries_the_recording_state()
    {
        // The title is what the taskbar button and Alt+Tab show.
        var (window, viewModel) = Open();
        window.Title.ShouldBe($"{Path.GetFileName(workspace)} - mumblr");

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        window.Title.ShouldStartWith("\u25CF Recording");

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        window.Title.ShouldNotContain("Recording");
    }

    // ---------------------------------------------------------------- the command field

    private static TextBox Field(MainWindow window)
    {
        var box = window.FindControl<TextBox>("Composer")!;
        box.Focus();
        return box;
    }

    private static void Press(MainWindow window, PhysicalKey key) => window.KeyPressQwerty(key, RawInputModifiers.None);

    private static Point Centre(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    [AvaloniaFact]
    public async Task The_menu_is_worked_with_the_keyboard_alone()
    {
        var (window, viewModel) = Open();
        var box = Field(window);

        window.KeyTextInput("/");
        viewModel.Composer.IsMenuOpen.ShouldBeTrue();
        viewModel.Composer.Selected!.Name.ShouldBe("grammar");

        Press(window, PhysicalKey.ArrowDown);
        viewModel.Composer.Selected!.Name.ShouldBe("prompt");

        Press(window, PhysicalKey.Tab);
        box.Text.ShouldBe("/prompt ");
        box.CaretIndex.ShouldBe("/prompt ".Length);
        box.IsFocused.ShouldBeTrue();
        viewModel.Composer.IsMenuOpen.ShouldBeFalse();

        window.KeyTextInput("kurz");
        Press(window, PhysicalKey.Enter);
        await PumpAsync();

        claude.Calls.Single().Command.ShouldEndWith("The author adds: kurz");
        box.Text.ShouldBeNullOrEmpty();
    }

    [AvaloniaFact]
    public void Escape_closes_the_menu_and_keeps_what_was_typed()
    {
        var (window, viewModel) = Open();
        var box = Field(window);
        window.KeyTextInput("/gr");

        Press(window, PhysicalKey.Escape);

        viewModel.Composer.IsMenuOpen.ShouldBeFalse();
        box.Text.ShouldBe("/gr");
    }

    [AvaloniaFact]
    public void Clicking_an_entry_completes_it_and_leaves_the_keyboard_in_the_field()
    {
        var (window, viewModel) = Open();
        var box = Field(window);
        window.KeyTextInput("/");
        window.UpdateLayout();
        var entry = window.FindControl<ListBox>("SkillList")!.GetVisualDescendants().OfType<ListBoxItem>().Last();

        var at = Centre(entry, window);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);

        box.Text.ShouldBe("/prompt ");
        box.CaretIndex.ShouldBe(box.Text!.Length);
        box.IsFocused.ShouldBeTrue();
        viewModel.Composer.IsMenuOpen.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task The_same_place_holds_to_speak_and_runs_what_was_typed()
    {
        var (window, _) = Open();
        var hold = window.FindControl<Button>("CommandButton")!;
        var run = window.FindControl<Button>("RunButton")!;
        hold.IsVisible.ShouldBeTrue();
        run.IsVisible.ShouldBeFalse();

        var at = Centre(hold, window);
        window.MouseDown(at, MouseButton.Left);
        await PumpAsync();
        capture.Emit(new byte[640]);
        window.MouseUp(at, MouseButton.Left);
        await PumpAsync();
        claude.Calls.Single().Command.ShouldBe("letzten Satz loeschen");

        Field(window);
        window.KeyTextInput("x");
        hold.IsVisible.ShouldBeFalse();
        run.IsVisible.ShouldBeTrue();
    }

    [AvaloniaFact]
    public void Escape_puts_the_page_back_from_the_history()
    {
        var (window, viewModel) = Open();
        viewModel.ToggleHistoryCommand.Execute(null);
        window.FindControl<Border>("History")!.IsVisible.ShouldBeTrue();

        Field(window);
        Press(window, PhysicalKey.Escape);

        window.FindControl<Border>("History")!.IsVisible.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Escape_calls_off_a_running_edit()
    {
        var (window, viewModel) = Open();
        claude.AsyncBehaviour = (_, _) => new TaskCompletionSource<CommandResult>().Task;

        Field(window);
        window.KeyTextInput("x");
        Press(window, PhysicalKey.Enter);
        await PumpAsync();
        window.FindControl<Button>("CancelButton")!.IsEffectivelyVisible.ShouldBeTrue();
        window.FindControl<Button>("CommandButton")!.IsVisible.ShouldBeFalse();

        Press(window, PhysicalKey.Escape);
        await PumpAsync();

        viewModel.IsCommanding.ShouldBeFalse();
        window.FindControl<Border>("EditCard")!.IsVisible.ShouldBeFalse();
        var field = window.FindControl<TextBox>("Composer")!;
        field.Text.ShouldBe("x");
        field.CaretIndex.ShouldBe(1);
    }

    [AvaloniaFact]
    public async Task The_button_stays_under_the_finger_until_it_is_let_go()
    {
        // A control that is hidden while held gets no release, and the command would never end.
        var (window, viewModel) = Open();
        window.Width = window.MinWidth;
        await SettleAsync(window);
        var band = window.FindControl<Border>("ClaudeBand")!;
        var height = band.Bounds.Height;
        var hold = window.FindControl<Button>("CommandButton")!;
        window.MouseDown(Centre(hold, window), MouseButton.Left);
        await SettleAsync(window);

        viewModel.IsSpeakingCommand.ShouldBeTrue();
        band.Bounds.Height.ShouldBe(height);
        hold.IsEffectivelyVisible.ShouldBeTrue();
        hold.IsEffectivelyEnabled.ShouldBeTrue();
        window.FindControl<Border>("ClaudeBand")!.Classes.ShouldContain("you");

        window.MouseUp(Centre(hold, window), MouseButton.Left);
        await PumpAsync();
    }

    // ---------------------------------------------------------------- the page

    [AvaloniaFact]
    public async Task What_an_undo_takes_along_is_said_and_can_be_had_back()
    {
        var (window, viewModel) = Open();
        window.Text = "Alt.";
        claude.FileContentAfterRun = "Neu eins.";
        viewModel.Composer.Text = "neu";
        await viewModel.Composer.SubmitCommand.ExecuteAsync(null);
        const string typed = "Neu, eins. Ein langer Absatz.";
        window.Text = typed;

        viewModel.RevertLastCommandCommand.Execute(null);
        window.Text.ShouldBe("Alt.");
        viewModel.StatusMessage.ShouldContain("Ctrl+Z");

        window.FindControl<TextEditor>("Editor")!.TextArea.Focus();
        window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        window.Text.ShouldBe(typed);
    }

    [AvaloniaFact]
    public async Task The_editors_own_undo_is_locked_with_the_editor()
    {
        var (window, viewModel) = Open();
        var editor = window.FindControl<TextEditor>("Editor")!;
        editor.Document.Insert(0, "Gesagt.");
        editor.Document.Insert(7, " Mehr.");

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        editor.TextArea.Focus();
        window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        window.Text.ShouldBe("Gesagt. Mehr.");

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        window.Text.ShouldBe("Gesagt.");
    }

    private static string Long(string sentence) => string.Join("\n\n", Enumerable.Repeat(sentence, 60));

    private async Task SettleAsync(MainWindow window)
    {
        window.UpdateLayout();
        await PumpAsync();
        window.UpdateLayout();
        await PumpAsync();
    }

    [AvaloniaFact]
    public async Task Dictation_is_followed_to_the_end_of_a_long_text()
    {
        var (window, viewModel) = Open();
        var editor = window.FindControl<TextEditor>("Editor")!;
        window.Text = Long("Ein Absatz.");
        window.CaretOffset = window.Text.Length;
        await SettleAsync(window);

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Der letzte Satz.");
        await SettleAsync(window);

        var end = editor.ExtentHeight - editor.ViewportHeight;
        end.ShouldBeGreaterThan(200);
        editor.VerticalOffset.ShouldBe(end, 1);
    }

    [AvaloniaFact]
    public async Task A_page_that_grows_after_a_take_does_not_jump_to_its_end()
    {
        // Avalonia keeps "scroll to the end" as a wish, and on a page that still fits it stays open:
        // the first paste that made the text longer than the window used to redeem it.
        var (window, viewModel) = Open();
        var editor = window.FindControl<TextEditor>("Editor")!;
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Ein kurzer Satz.");
        await SettleAsync(window);
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await SettleAsync(window);

        editor.Document.Insert(0, Long("Eingefügt."));
        await SettleAsync(window);

        editor.ExtentHeight.ShouldBeGreaterThan(editor.ViewportHeight + 200);
        editor.VerticalOffset.ShouldBe(0, 1);
    }

    [AvaloniaFact]
    public async Task An_edit_shows_the_place_it_changed_and_the_next_take_still_goes_to_the_end()
    {
        var (window, viewModel) = Open();
        var editor = window.FindControl<TextEditor>("Editor")!;
        window.Text = Long("Ein Absatz.");
        window.CaretOffset = window.Text.Length;
        await SettleAsync(window);
        editor.ScrollToEnd();
        await SettleAsync(window);

        claude.FileContentAfterRun = "Ein neuer Anfang.\n\n" + window.Text;
        viewModel.Composer.Text = "schreib einen Anfang";
        await viewModel.Composer.SubmitCommand.ExecuteAsync(null);
        await SettleAsync(window);

        editor.VerticalOffset.ShouldBe(0, 1);
        window.CaretOffset.ShouldBe(window.Text.Length);
    }

    [AvaloniaFact]
    public async Task Words_still_being_decided_on_are_drawn_but_not_written()
    {
        var (window, viewModel) = Open();
        var editor = window.FindControl<TextEditor>("Editor")!;
        window.Text = "Anfang";
        window.CaretOffset = 6;
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await SettleAsync(window);
        var before = editor.TextArea.TextView.VisualLines[0].VisualLength;

        engines.Last!.Partial("noch unsicher");
        await SettleAsync(window);

        window.Text.ShouldBe("Anfang");
        editor.TextArea.TextView.VisualLines[0].VisualLength.ShouldBeGreaterThan(before);
        window.FindControl<TextBlock>("PageHint")!.Text.ShouldBeNullOrEmpty();
    }

    [AvaloniaFact]
    public async Task The_card_makes_room_for_itself_and_gives_it_back()
    {
        var (window, viewModel) = Open();
        var editor = window.FindControl<TextEditor>("Editor")!;
        await SettleAsync(window);
        var before = editor.Padding.Bottom;

        claude.FileContentAfterRun = "Anders.";
        viewModel.Composer.Text = "anders";
        await viewModel.Composer.SubmitCommand.ExecuteAsync(null);
        await SettleAsync(window);
        editor.Padding.Bottom.ShouldBeGreaterThan(before + 30);

        viewModel.CloseEditCardCommand.Execute(null);
        await SettleAsync(window);
        editor.Padding.Bottom.ShouldBe(before);
    }

    public void Dispose()
    {
        viewModel?.Shutdown();
        window?.Close();
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, null);

        TestDirectories.Delete(workspace);
    }
}
