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
    private readonly FakeHerdr herdr = new();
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
            fileWatcherFactory: (_, _, _) => new NoWatcher(),
            herdr: herdr);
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

    // ---------------------------------------------------------------- too early for herdr

    /// <summary>
    /// Enter is what comes after To herdr, over there. Whoever presses it before the text has arrived is still in
    /// this window, and it must not mean anything here: no line in the text, no second paste, no new take.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(PhysicalKey.Enter, true, false)]
    [InlineData(PhysicalKey.NumPadEnter, true, false)]
    [InlineData(PhysicalKey.Space, true, false)]
    [InlineData(PhysicalKey.Enter, false, false)]
    [InlineData(PhysicalKey.Enter, true, true)]
    [InlineData(PhysicalKey.Space, true, true)]
    [InlineData(PhysicalKey.Enter, false, true)]
    public async Task A_key_pressed_too_early_for_herdr_does_nothing_here(PhysicalKey key, bool arrives, bool zen)
    {
        herdr.Installed = true;
        herdr.Result = new(arrives, "herdr says something");
        var (window, viewModel) = Open();
        await viewModel.HerdrSearch;
        viewModel.CopiesNote = false;
        viewModel.IsZen = zen;
        // Its window does not come, so the user is still here after all of it.
        viewModel.ShowHerdr = _ => false;
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Der Anfang");
        await PumpAsync();
        var (words, arrival) = (new TaskCompletionSource(), new TaskCompletionSource());
        engines.Last!.StopGate = words;
        herdr.Gate = arrival;

        window.UpdateLayout();
        var button = window.FindControl<Button>(zen ? "ZenHerdrButton" : "HerdrButton")!;
        async Task PressAsync(string says, string text, int pasted)
        {
            button.GetVisualDescendants().OfType<TextBlock>().First().Text.ShouldBe(says);
            for (var i = 0; i < 2; i++)
            {
                window.KeyPressQwerty(key, RawInputModifiers.None);
                window.KeyReleaseQwerty(key, RawInputModifiers.None);
                await PumpAsync();
            }

            window.Text.ShouldBe(text);
            herdr.Pasted.Count.ShouldBe(pasted);
            engines.Created.Count.ShouldBe(1);
            claude.Calls.ShouldBeEmpty();
        }

        var at = Middle(button, window);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        await PumpAsync();
        await PressAsync("Writing\u2026", "Der Anfang", 0);

        engines.Last!.Commit("und der Schluss.");
        await PumpAsync();
        await PressAsync("Writing\u2026", "Der Anfang und der Schluss.", 0);

        words.SetResult();
        await PumpAsync();
        await PressAsync("Sending\u2026", "Der Anfang und der Schluss.", 0);

        arrival.SetResult();
        await PumpAsync();
        await PressAsync(arrives ? "Sent" : "To herdr", arrives ? "" : "Der Anfang und der Schluss.", 1);
        viewModel.IsRecording.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- the footer and the way out

    private static Point Middle(Control control, Visual window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static async Task HoldForAsync(TimeSpan time)
    {
        for (var until = DateTime.UtcNow + time; DateTime.UtcNow < until;)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static readonly TimeSpan ShortHold = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan LongEnough = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// A press that must not become a hold gets an hour for it: on a busy build machine the 350 ms are over
    /// before the release has been handled.
    /// </summary>
    private static Mumblr.App.Views.Controls.HoldButton ClearButton(MainWindow window, TimeSpan holdTime)
    {
        var button = window.FindControl<Mumblr.App.Views.Controls.HoldButton>("ClearButton")!;
        button.HoldTime = holdTime;
        return button;
    }

    [AvaloniaFact]
    public async Task Clear_wants_to_be_held_and_a_click_only_says_so()
    {
        var (window, viewModel) = Open();
        window.Text = "Ein Gedanke.";
        await PumpAsync();
        window.UpdateLayout();
        var button = ClearButton(window, TimeSpan.FromHours(1));
        var clear = Middle(button, window);

        window.MouseDown(clear, MouseButton.Left);
        button.Classes.Contains(":holding").ShouldBeTrue();
        window.MouseUp(clear, MouseButton.Left);
        button.Classes.Contains(":holding").ShouldBeFalse();
        await PumpAsync();

        window.Text.ShouldBe("Ein Gedanke.");
        viewModel.FooterText.ShouldBe("Hold the button to clear the page.");

        button.HoldTime = ShortHold;
        window.MouseDown(clear, MouseButton.Left);
        await HoldForAsync(LongEnough);
        window.Text.ShouldBeEmpty("it does not wait for the release");
        window.MouseUp(clear, MouseButton.Left);
        await PumpAsync();

        viewModel.CommandLog.ShouldHaveSingleItem();
        viewModel.IsEditCardOpen.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task Moving_off_the_button_calls_it_off()
    {
        var (window, _) = Open();
        window.Text = "Ein Gedanke.";
        await PumpAsync();
        window.UpdateLayout();
        var button = ClearButton(window, TimeSpan.FromHours(1));
        var clear = Middle(button, window);

        window.MouseDown(clear, MouseButton.Left);
        window.MouseMove(clear + new Point(2, 0), RawInputModifiers.LeftMouseButton);
        button.Classes.Contains(":holding").ShouldBeTrue();
        window.MouseMove(clear - new Point(0, 200), RawInputModifiers.LeftMouseButton);
        button.Classes.Contains(":holding").ShouldBeFalse();
        window.MouseUp(clear - new Point(0, 200), MouseButton.Left);

        window.Text.ShouldBe("Ein Gedanke.");
    }

    /// <summary>The whole way, with the undo of the editor in between, which knows nothing of the other one.</summary>
    [AvaloniaFact]
    public async Task A_page_that_ctrl_z_brought_back_is_not_there_twice_after_an_undo()
    {
        var (window, viewModel) = Open();
        window.Text = "Ein Gedanke.";
        await PumpAsync();
        viewModel.ClearCommand.Execute(null);
        window.FindControl<TextEditor>("Editor")!.Undo();
        window.Text.ShouldBe("Ein Gedanke.");

        viewModel.RevertLastCommandCommand.Execute(null);

        window.Text.ShouldBe("Ein Gedanke.");
    }

    [AvaloniaTheory]
    [InlineData(PhysicalKey.Enter)]
    [InlineData(PhysicalKey.Space)]
    public async Task Clear_can_be_held_with_a_key(PhysicalKey key)
    {
        var (window, _) = Open();
        window.Text = "Ein Gedanke.";
        await PumpAsync();
        var button = ClearButton(window, TimeSpan.FromHours(1));
        button.Focus();

        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        await PumpAsync();
        window.Text.ShouldBe("Ein Gedanke.");

        button.HoldTime = ShortHold;
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyPressQwerty(key, RawInputModifiers.None); // the keyboard repeats while it is down
        await HoldForAsync(LongEnough);
        window.Text.ShouldBeEmpty();
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
    }

    [AvaloniaFact]
    public async Task A_recording_that_starts_under_the_finger_is_not_cleared()
    {
        var (window, viewModel) = Open();
        window.Text = "Ein Gedanke.";
        await PumpAsync();
        window.UpdateLayout();

        var button = ClearButton(window, TimeSpan.FromMilliseconds(300));
        window.MouseDown(Middle(button, window), MouseButton.Left);
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        button.Classes.Contains(":holding").ShouldBeFalse();
        await HoldForAsync(LongEnough);

        window.Text.ShouldBe("Ein Gedanke.");
    }

    [AvaloniaFact]
    public void The_pin_keeps_the_window_in_front()
    {
        var (window, _) = Open();
        window.Topmost.ShouldBeFalse();
        var pin = Middle(window.FindControl<Button>("PinButton")!, window);

        window.MouseDown(pin, MouseButton.Left);
        window.MouseUp(pin, MouseButton.Left);
        window.Topmost.ShouldBeTrue();

        window.MouseDown(pin, MouseButton.Left);
        window.MouseUp(pin, MouseButton.Left);
        window.Topmost.ShouldBeFalse();
    }

    /// <summary>The click that brings the window back may be one on Undo, and must meet the row it was meant for.</summary>
    [AvaloniaFact]
    public async Task A_change_made_elsewhere_comes_in_behind_the_click_that_brought_the_window_back()
    {
        var (window, viewModel) = Open();
        window.Text = "Eins.";
        await viewModel.CopyCommand.ExecuteAsync(null);
        await PumpAsync();
        File.WriteAllText(viewModel.DocumentPath, "Eins. Zwei.");

        var other = new Window();
        other.Show();

        // The button is down before the catching up gets its turn. The other way round than on Windows, where the
        // window comes first, because the headless MouseDown runs everything that is waiting.
        window.MouseDown(new Point(5, 5), MouseButton.Left);
        window.Activate();
        await PumpAsync();
        window.Text.ShouldBe("Eins.");
        window.MouseUp(new Point(5, 5), MouseButton.Left);
        await PumpAsync();
        window.Text.ShouldBe("Eins. Zwei.");
        other.Close();
    }

    [AvaloniaFact]
    public async Task A_click_on_the_file_name_opens_the_file()
    {
        var (window, viewModel) = Open();
        string? opened = null;
        viewModel.OpenFile = path =>
        {
            opened = path;
            return null;
        };
        await PumpAsync();
        window.UpdateLayout();
        var name = Middle(window.FindControl<Button>("FileButton")!, window);

        window.MouseDown(name, MouseButton.Left);
        window.MouseUp(name, MouseButton.Left);

        opened.ShouldBe(viewModel.DocumentPath);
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
