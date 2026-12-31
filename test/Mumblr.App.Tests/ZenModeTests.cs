using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mumblr.App.ViewModels;
using Mumblr.App.Views;
using Mumblr.Core.Config;
using Mumblr.Core.Hotkeys;
using Mumblr.Core.Stt;

namespace Mumblr.App.Tests;

/// <summary>The window as one row: what it looks like then, and what it still has to say.</summary>
[Collection(ApiKeyCollection.Name)]
public sealed class ZenModeTests : IDisposable
{
    private readonly string workspace = Path.Combine(Path.GetTempPath(), $"mumblr-zen-{Guid.NewGuid():N}");
    private readonly FakeSttEngineFactory engines = new();
    private readonly FakeClaudeRunner claude = new();
    private readonly FakeHotkeyService hotkeys = new();
    private readonly FakeCapture capture = new();
    private readonly FakeHerdr herdr = new() { Installed = true };
    private readonly ConfigStore store;
    private MainWindow? window;
    private MainViewModel? viewModel;

    public ZenModeTests()
    {
        Directory.CreateDirectory(workspace);
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, "test-key");
        store = new ConfigStore(Path.Combine(workspace, "config.json"));
        Configure(c =>
        {
            c.MicrophoneDeviceId = "dev-1";
            c.Copy.SpeechToTextNote = false;
            c.Hotkeys.Enabled = true;
        });
    }

    private void Configure(Action<MumblrConfig> change)
    {
        var config = store.Load();
        change(config);
        store.Save(config);
    }

    private async Task<(MainWindow Window, MainViewModel ViewModel)> OpenAsync(bool zen = true)
    {
        window = new MainWindow();
        viewModel = new MainViewModel(
            workspace, window, store, new FakeDeviceEnumerator(), capture, hotkeys, claude, engines, new FakeUpdateService(),
            skills: new FakeSkills(), fileWatcherFactory: (_, _, _) => new NoWatcher(), herdr: herdr)
        {
            ShowHerdr = _ => true,
        };
        window.DataContext = viewModel;
        window.Show();
        viewModel.Initialize();
        await viewModel.HerdrSearch;
        viewModel.IsZen = zen;
        await SettleAsync();
        return (window, viewModel);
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

    private async Task DictateAsync(string text)
    {
        await viewModel!.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit(text);
        await SettleAsync();
    }

    // ---------------------------------------------------------------- the shape

    [AvaloniaFact]
    public async Task The_window_becomes_a_row_in_front_of_everything_and_the_window_again()
    {
        var (window, viewModel) = await OpenAsync(zen: false);
        var (size, position) = (new Size(window.Width, window.Height), window.Position);

        viewModel.ToggleZenCommand.Execute(null);
        await SettleAsync();

        new Size(window.Width, window.Height).ShouldBe(WindowShape.ZenSize);
        window.WindowDecorations.ShouldBe(WindowDecorations.None);
        window.CanResize.ShouldBeFalse();
        window.Topmost.ShouldBeTrue();
        window.FindControl<Border>("ZenRow")!.IsEffectivelyVisible.ShouldBeTrue();
        window.FindControl<Grid>("FullWindow")!.IsEffectivelyVisible.ShouldBeFalse();
        window.ShowInTaskbar.ShouldBeTrue("it is the only way to close it with the mouse");

        window.Position = new(300, 200);
        await SettleAsync();
        viewModel.ToggleZenCommand.Execute(null);
        await SettleAsync();

        new Size(window.Width, window.Height).ShouldBe(size);
        window.Position.ShouldBe(position);
        window.WindowDecorations.ShouldBe(WindowDecorations.Full);
        window.CanResize.ShouldBeTrue();
        window.MinWidth.ShouldBe(400);
        window.Topmost.ShouldBeFalse("nobody has pinned the window");
        store.Load().AlwaysOnTop.ShouldBeFalse();

        viewModel.ToggleZenCommand.Execute(null);
        window.Position.ShouldBe(new PixelPoint(300, 200), "it goes back to where it was dragged");
    }

    [AvaloniaFact]
    public async Task What_is_written_down_is_both_places_and_which_of_them_it_was()
    {
        var (window, viewModel) = await OpenAsync(zen: false);
        var full = window.Shape.Now!;
        full.InZen.ShouldBeFalse();

        viewModel.IsZen = true;
        await SettleAsync();
        window.Position = new(300, 200);
        await SettleAsync();

        window.Shape.Now.ShouldBe(full with { Zen = new(300, 200), InZen = true });
    }

    [AvaloniaFact]
    public async Task It_can_be_a_row_from_the_start()
    {
        window = new MainWindow();
        viewModel = new MainViewModel(
            workspace, window, store, new FakeDeviceEnumerator(), capture, hotkeys, claude, engines, new FakeUpdateService(),
            skills: new FakeSkills(), fileWatcherFactory: (_, _, _) => new NoWatcher(), herdr: herdr);
        window.DataContext = viewModel;
        window.Shape.Full = new(40, 30, 500, 640);
        window.Shape.Zen = new(300, 200);

        viewModel.IsZen = true;
        window.Show();
        viewModel.Initialize();
        await SettleAsync();

        window.Position.ShouldBe(new PixelPoint(300, 200));
        window.ClientSize.ShouldBe(WindowShape.ZenSize);

        viewModel.IsZen = false;
        await SettleAsync();
        window.Position.ShouldBe(new PixelPoint(40, 30));
        window.ClientSize.ShouldBe(new Size(500, 640));
    }

    [AvaloniaFact]
    public async Task A_maximized_window_is_maximized_again_and_knows_the_size_below_it()
    {
        var (window, viewModel) = await OpenAsync(zen: false);
        var size = new Size(window.Width, window.Height);
        window.WindowState = WindowState.Maximized;
        await SettleAsync();

        viewModel.IsZen = true;
        await SettleAsync();
        window.WindowState.ShouldBe(WindowState.Normal);
        window.Shape.Now!.Maximized.ShouldBeTrue();

        viewModel.IsZen = false;
        await SettleAsync();
        window.WindowState.ShouldBe(WindowState.Maximized);
        window.Shape.Now!.ShouldSatisfyAllConditions(
            now => new Size(now.Width, now.Height).ShouldBe(size),
            now => now.Maximized.ShouldBeTrue());
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Everything_in_the_row_has_the_room_it_needs(bool hasHerdr)
    {
        Configure(c => c.Zen.PressEnter = true);
        herdr.Installed = hasHerdr;
        var (window, viewModel) = await OpenAsync();
        var row = window.FindControl<Border>("ZenRow")!;

        void ShouldFit()
        {
            window.UpdateLayout();
            var buttons = row.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.TemplatedParent is null).ToList();
            buttons.Count.ShouldBe(3);
            double last = 0;
            foreach (var button in buttons.OrderBy(b => b.TranslatePoint(default, row)!.Value.X))
            {
                var left = button.TranslatePoint(default, row)!.Value;
                left.X.ShouldBeGreaterThanOrEqualTo(last, button.Name);
                last = left.X + button.Bounds.Width;
                left.Y.ShouldBeGreaterThanOrEqualTo(4);
                (left.Y + button.Bounds.Height).ShouldBeLessThanOrEqualTo(row.Bounds.Height - 4);
                foreach (var part in button.GetVisualDescendants().OfType<Control>().Where(c => c is TextBlock or Avalonia.Controls.Shapes.Path && c.IsEffectivelyVisible))
                {
                    var at = part.TranslatePoint(default, button)!.Value.X;
                    at.ShouldBeGreaterThanOrEqualTo(6, $"{button.Name} {(part as TextBlock)?.Text}");
                    (at + part.DesiredSize.Width).ShouldBeLessThanOrEqualTo(button.Bounds.Width - 6, $"{button.Name} {(part as TextBlock)?.Text}");
                }
            }

            last.ShouldBeLessThanOrEqualTo(row.Bounds.Width);
        }

        ShouldFit();
        var starting = engines.NextStart = new();
        var recording = viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        viewModel.RecordButtonText.ShouldBe("Starting");
        ShouldFit();
        starting.SetResult();
        await recording;
        ShouldFit();

        engines.Last!.Commit("Der Text.");
        engines.Last.StopGate = new();
        herdr.Gate = new();
        var sending = hasHerdr ? viewModel.SendToHerdrCommand.ExecuteAsync(null) : viewModel.CopyAwayCommand.ExecuteAsync(null);
        await SettleAsync();
        viewModel.RecordButtonText.ShouldBe("Stopping");
        (hasHerdr ? viewModel.HerdrButtonText : viewModel.ZenCopyButtonText).ShouldBe("Writing\u2026");
        ShouldFit();

        engines.Last.StopGate.SetResult();
        await SettleAsync();
        ShouldFit();
        herdr.Gate.SetResult();
        await sending;
        ShouldFit();
    }

    // ---------------------------------------------------------------- Enter

    [AvaloniaTheory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task Enter_is_pressed_only_in_Zen_mode_and_only_if_somebody_asked_for_it(bool wanted, bool zen, bool pressed)
    {
        Configure(c => c.Zen.PressEnter = wanted);
        var (window, viewModel) = await OpenAsync(zen);
        window.FindControl<Avalonia.Controls.Shapes.Path>("EnterMark")!.IsVisible.ShouldBe(pressed);

        await DictateAsync("Bau das um.");
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);

        herdr.Pasted.ShouldBe(["Bau das um."]);
        herdr.Entered.ShouldBe([pressed]);
    }

    [Fact]
    public void Nobody_has_it_who_has_not_switched_it_on() => new MumblrConfig().Zen.PressEnter.ShouldBeFalse();

    [AvaloniaFact]
    public async Task What_was_on_the_button_counts_and_not_what_is_there_by_the_time_the_words_are()
    {
        Configure(c => c.Zen.PressEnter = true);
        var (_, viewModel) = await OpenAsync(zen: false);
        await DictateAsync("Bau das um.");
        engines.Last!.StopGate = new();

        var sending = viewModel.SendToHerdrCommand.ExecuteAsync(null);
        await SettleAsync();
        viewModel.IsZen = true;
        engines.Last.StopGate.SetResult();
        await sending;

        herdr.Entered.ShouldBe([false]);
    }

    [AvaloniaFact]
    public async Task A_take_without_its_end_is_not_sent_and_so_gets_no_Enter()
    {
        Configure(c => c.Zen.PressEnter = true);
        var (window, viewModel) = await OpenAsync();
        await DictateAsync("Lösch auf keinen Fall");
        engines.Last!.FailureOnStop = new InvalidOperationException("The last words did not arrive");

        await viewModel.SendToHerdrCommand.ExecuteAsync(null);

        herdr.Pasted.ShouldBeEmpty();
        window.Text.ShouldBe("Lösch auf keinen Fall");
        viewModel.HasZenNotice.ShouldBeTrue();
        viewModel.ZenNoticeNeedsYou.ShouldBeTrue();
        viewModel.ZenNotice.ShouldContain("Not sent to herdr");
    }

    [AvaloniaFact]
    public async Task An_Enter_that_was_not_pressed_is_said_although_the_text_has_arrived()
    {
        Configure(c => c.Zen.PressEnter = true);
        herdr.Result = new(true, "The text is in the terminal, but Enter was not pressed: no agent is running there.", AwaitsEnter: true);
        var (window, viewModel) = await OpenAsync();
        await DictateAsync("Bau das um.");

        await viewModel.SendToHerdrCommand.ExecuteAsync(null);

        window.Text.ShouldBeEmpty();
        viewModel.ZenNotice.ShouldStartWith("The text is in the terminal");
        viewModel.ZenNoticeNeedsYou.ShouldBeTrue();

        // Answered by the next one that goes through.
        herdr.Result = new(true, "Sent to claude, with Enter");
        await DictateAsync("Und das auch.");
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        viewModel.HasZenNotice.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- what it says

    [AvaloniaFact]
    public async Task What_worked_is_on_the_button_and_nowhere_else()
    {
        var (window, viewModel) = await OpenAsync();
        await DictateAsync("Bau das um.");

        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        await SettleAsync();

        viewModel.HerdrButtonText.ShouldBe("Sent");
        viewModel.HasZenNotice.ShouldBeFalse();
        window.FindControl<Avalonia.Controls.Primitives.Popup>("ZenNotice")!.IsOpen.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task What_did_not_happen_is_said_and_can_be_dismissed()
    {
        var (window, viewModel) = await OpenAsync();
        var notice = window.FindControl<Avalonia.Controls.Primitives.Popup>("ZenNotice")!;

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        await SettleAsync();

        viewModel.ZenNotice.ShouldBe("Nothing to send yet.");
        viewModel.ZenNoticeNeedsYou.ShouldBeFalse();
        notice.IsOpen.ShouldBeTrue();

        viewModel.DismissZenNoticeCommand.Execute(null);
        await SettleAsync();
        notice.IsOpen.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task A_warning_from_before_is_not_lost_on_the_way_in_or_out()
    {
        herdr.Result = new(false, "herdr is not running.");
        var (window, viewModel) = await OpenAsync(zen: false);
        window.Text = "Der Text.";
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        viewModel.IsWarning.ShouldBeTrue();

        viewModel.IsZen = true;
        await SettleAsync();
        window.FindControl<Avalonia.Controls.Primitives.Popup>("ZenNotice")!.IsOpen.ShouldBeTrue();

        viewModel.IsZen = false;
        await SettleAsync();
        window.FindControl<Avalonia.Controls.Primitives.Popup>("ZenNotice")!.IsOpen.ShouldBeFalse();
        viewModel.IsWarning.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task An_edit_that_failed_is_said_there_too()
    {
        // The hotkeys work in Zen mode like anywhere else, and the card over the page is not to be seen.
        var (_, viewModel) = await OpenAsync();
        engines.ClipFailure = new InvalidOperationException("no");

        hotkeys.PressCommandKey();
        await SettleAsync();
        hotkeys.ReleaseCommandKey();
        await SettleAsync();

        viewModel.HasZenNotice.ShouldBeTrue();
        viewModel.ZenNoticeNeedsYou.ShouldBeTrue();
        viewModel.DismissZenNoticeCommand.Execute(null);
        viewModel.HasZenNotice.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task What_was_cleared_can_be_undone_once_the_window_is_back()
    {
        var (window, viewModel) = await OpenAsync();
        await DictateAsync("Bau das um.");
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        viewModel.IsEditCardExpiring.ShouldBeFalse("nobody sees the time run out");

        viewModel.IsZen = false;

        viewModel.IsEditCardOpen.ShouldBeTrue();
        viewModel.IsEditCardExpiring.ShouldBeTrue();
        viewModel.RevertLastCommandCommand.Execute(null);
        window.Text.ShouldBe("Bau das um.");
    }

    [AvaloniaFact]
    public async Task Text_nobody_sees_is_mentioned_before_it_goes_along()
    {
        var (window, viewModel) = await OpenAsync(zen: false);
        window.Text = "Von vorhin.";
        await SettleAsync();

        viewModel.IsZen = true;
        viewModel.ZenNotice.ShouldBe("There is text on the page. It goes along with what you say next.");
        viewModel.ZenNoticeNeedsYou.ShouldBeFalse();
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        viewModel.HasZenNotice.ShouldBeFalse();

        hotkeys.Trigger(HotkeyAction.RevertCommand);
        await SettleAsync();
        window.Text.ShouldBe("Von vorhin.");
        viewModel.ZenNotice.ShouldBe("Your text is back on the page. It goes along with what you say next.");

        window.Text = "";
        await SettleAsync();
        hotkeys.Trigger(HotkeyAction.RevertCommand);
        await SettleAsync();
        viewModel.ZenNotice.ShouldBe("Nothing to undo.");
    }

    [AvaloniaFact]
    public async Task It_is_mentioned_after_the_warning_that_was_in_its_place()
    {
        herdr.Result = new(false, "herdr is not running.");
        var (window, viewModel) = await OpenAsync(zen: false);
        window.Text = "Von vorhin.";
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        viewModel.IsZen = true;
        viewModel.ZenNotice.ShouldStartWith("herdr is not running");

        viewModel.DismissZenNoticeCommand.Execute(null);
        viewModel.ZenNotice.ShouldStartWith("There is text on the page.");

        viewModel.DismissZenNoticeCommand.Execute(null);
        viewModel.HasZenNotice.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task The_copy_key_leaves_an_empty_page_as_the_button_does()
    {
        var (window, viewModel) = await OpenAsync();
        await DictateAsync("Bau das um.");
        var words = engines.Last!.StopGate = new();

        hotkeys.Trigger(HotkeyAction.Copy);
        hotkeys.Trigger(HotkeyAction.Copy);
        await SettleAsync();
        words.SetResult();
        await SettleAsync();

        viewModel.IsRecording.ShouldBeFalse();
        viewModel.ZenCopyButtonText.ShouldBe("Copied");
        window.Text.ShouldBeEmpty();
        viewModel.HasZenNotice.ShouldBeFalse("the second press came too early to mean anything");
    }

    [AvaloniaFact]
    public async Task Nothing_to_copy_does_not_take_the_place_of_a_warning()
    {
        herdr.Result = new(false, "herdr is not running.");
        var (window, viewModel) = await OpenAsync();
        await DictateAsync("Bau das um.");
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        window.Text = "";
        await SettleAsync();

        await viewModel.CopyCommand.ExecuteAsync(null);

        viewModel.ZenNotice.ShouldStartWith("herdr is not running");
    }

    [AvaloniaFact]
    public async Task A_copy_that_an_edit_got_ahead_of_is_still_said_when_the_edit_is_done()
    {
        herdr.Installed = false;
        var (window, viewModel) = await OpenAsync();
        await DictateAsync("Bau das um.");
        var words = engines.Last!.StopGate = new();
        claude.FileContentAfterRun = "Bau das bitte um.";

        var copying = viewModel.CopyAwayCommand.ExecuteAsync(null);
        await SettleAsync();
        hotkeys.PressCommandKey();
        await SettleAsync();
        words.SetResult();
        await copying;
        await SettleAsync();
        capture.Emit(new byte[640]);
        hotkeys.ReleaseCommandKey();
        for (var i = 0; i < 50 && (viewModel.IsCommandActive || viewModel.IsCommanding); i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            await SettleAsync();
        }

        window.Text.ShouldBe("Bau das bitte um.");
        viewModel.ZenNotice.ShouldStartWith("Not copied, because an edit started first.");

        await viewModel.CopyAwayCommand.ExecuteAsync(null);
        window.Text.ShouldBeEmpty();
        viewModel.HasZenNotice.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task The_row_says_which_window_it_is()
    {
        var (_, viewModel) = await OpenAsync();

        viewModel.ZenGripTooltip.ShouldStartWith($"{Path.GetFileName(workspace)} - mumblr");
    }

    [AvaloniaFact]
    public async Task Making_room_for_another_row_is_not_where_it_belongs()
    {
        var (window, viewModel) = await OpenAsync(zen: false);
        window.Shape.Zen = new(300, 200);
        window.Shape.OtherRows = () => [new(300, 200, 320, 54)];

        viewModel.IsZen = true;
        await SettleAsync();
        window.Position.ShouldBe(new PixelPoint(300, 138));
        window.Shape.Now!.Zen.ShouldBe(new(300, 200));

        window.Position = new(310, 90);
        await SettleAsync();
        window.Shape.Now!.Zen.ShouldBe(new(310, 90), "that was the user");
    }

    // ---------------------------------------------------------------- without herdr

    [AvaloniaFact]
    public async Task Copy_ends_the_take_and_leaves_an_empty_page()
    {
        herdr.Installed = false;
        var (window, viewModel) = await OpenAsync();
        window.FindControl<Button>("ZenHerdrButton")!.IsVisible.ShouldBeFalse();
        await DictateAsync("Der erste.");
        engines.Last!.TextOnStop = "Mit Schluss.";

        await viewModel.CopyAwayCommand.ExecuteAsync(null);
        await SettleAsync();

        viewModel.IsRecording.ShouldBeFalse();
        viewModel.ZenCopyButtonText.ShouldBe("Copied");
        viewModel.CommandLog[0].Response.ShouldBe("Cleared the page, because its text is on the clipboard now.");
        viewModel.CommandLog[0].TextBefore.ShouldBe("Der erste. Mit Schluss.");
        window.Text.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task A_take_that_broke_off_is_not_copied_as_if_it_were_whole()
    {
        herdr.Installed = false;
        var (window, viewModel) = await OpenAsync();
        await DictateAsync("Lösch auf keinen Fall");
        engines.Last!.FailureOnStop = new InvalidOperationException("The last words did not arrive");

        await viewModel.CopyAwayCommand.ExecuteAsync(null);

        window.Text.ShouldBe("Lösch auf keinen Fall");
        viewModel.ZenNoticeNeedsYou.ShouldBeTrue();

        await viewModel.CopyAwayCommand.ExecuteAsync(null);
        window.Text.ShouldBeEmpty("somebody has read it and wants it all the same");
    }

    public void Dispose()
    {
        viewModel?.Shutdown();
        window?.Close();
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, null);

        TestDirectories.Delete(workspace);
    }
}
