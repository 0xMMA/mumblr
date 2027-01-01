using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mumblr.App.ViewModels;
using Mumblr.App.Views;
using Mumblr.Core.Config;
using Mumblr.Core.Stt;

namespace Mumblr.App.Tests;

/// <summary>
/// The window is meant to stand beside a terminal, so the narrow end is the one that counts. What
/// these pin is that nothing is cut off or lies over something else there, in the states that need
/// the most room.
/// </summary>
[Collection(ApiKeyCollection.Name)]
public sealed class WindowLayoutTests : IDisposable
{
    private readonly string workspace = Path.Combine(Path.GetTempPath(), $"mumblr-{Guid.NewGuid():N}");
    private readonly FakeSttEngineFactory engines = new();
    private readonly FakeCapture capture = new();
    private readonly FakeHerdr herdr = new() { Installed = true };
    private MainViewModel? viewModel;
    private MainWindow? window;

    public WindowLayoutTests()
    {
        Directory.CreateDirectory(workspace);
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, "test-key");
    }

    private MainWindow Show(double? width = null)
    {
        var devices = new FakeDeviceEnumerator();
        devices.Devices.Clear();
        devices.Devices.Add(new("dev-1", "Microphone Array (Intel\u00AE Smart Sound Technology for Digital Microphones)"));

        var store = new ConfigStore(Path.Combine(workspace, "config.json"));
        var config = store.Load();
        config.MicrophoneDeviceId = "dev-1";
        config.Stt.Languages = ["de", "en", "pt"];
        config.Stt.LanguageCode = "pt";
        // Off on a first run, but the fullest footer is the one that has to fit.
        config.Hotkeys.Enabled = true;
        store.Save(config);

        window = new MainWindow();
        viewModel = new MainViewModel(
            workspace, window, store, devices, capture, new FakeHotkeyService(),
            new FakeClaudeRunner(), engines, new FakeUpdateService(),
            skills: new FakeSkills(),
            fileWatcherFactory: (_, _, _) => new NoWatcher(),
            herdr: herdr);

        window.DataContext = viewModel;
        if (width is not null)
            window.Width = width.Value;

        window.Show();
        viewModel.Initialize();
        // Found on another thread; the fullest first row is the one that has to fit.
        viewModel.HasHerdr = true;
        Settle();
        return window;
    }

    private void Settle()
    {
        Dispatcher.UIThread.RunJobs();
        window!.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>Everything that can be pressed or picked, where it stands in the window.</summary>
    private static List<(string Name, Rect Bounds)> Controls(MainWindow window) =>
    [
        .. window.GetVisualDescendants()
            .Where(v => v is Button or ComboBox or CheckBox or TextBox && v is Control { TemplatedParent: null, IsEffectivelyVisible: true })
            .Cast<Control>()
            .Select(c => (c.Name ?? $"{c.GetType().Name} {(c as ContentControl)?.Content}", new Rect(c.TranslatePoint(default, window)!.Value, c.Bounds.Size))),
    ];

    private static void ShouldFit(MainWindow window)
    {
        var controls = Controls(window);
        controls.Count.ShouldBeGreaterThanOrEqualTo(8);

        foreach (var (name, bounds) in controls)
        {
            bounds.Left.ShouldBeGreaterThanOrEqualTo(0, name);
            bounds.Right.ShouldBeLessThanOrEqualTo(window.ClientSize.Width, name);
            bounds.Bottom.ShouldBeLessThanOrEqualTo(window.ClientSize.Height, name);
            bounds.Width.ShouldBeGreaterThan(20, name);
        }

        for (var i = 0; i < controls.Count; i++)
            for (var j = i + 1; j < controls.Count; j++)
            {
                var overlap = controls[i].Bounds.Intersect(controls[j].Bounds);
                (overlap.Width > 0.5 && overlap.Height > 0.5).ShouldBeFalse($"{controls[i].Name} lies over {controls[j].Name}");
            }
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData(400.0)]
    [InlineData(1600.0)]
    public async Task Nothing_is_cut_off_or_covered(double? width)
    {
        var window = Show(width);
        ShouldFit(window);

        await viewModel!.ToggleRecordingCommand.ExecuteAsync(null);
        Settle();
        ShouldFit(window);
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        viewModel.SelectedSttMode = SttMode.Realtime;
        viewModel.UpdateVersion = "10.20.30-beta.11";
        viewModel.CommandLog.Add(new CommandLogItem());
        window.Text = "Ein Text, der sich l\u00F6schen l\u00E4sst.";
        viewModel.Composer.Text = "ein Befehl, der so lang ist, dass er in dem Feld ganz sicher umbrechen muss und zwar mehr als einmal";
        Settle();
        Controls(window).Select(c => c.Name).ShouldContain("ClearButton");
        ShouldFit(window);
    }

    [AvaloniaTheory]
    [InlineData(null, null)]
    [InlineData(400.0, 420.0)]
    public async Task A_lost_recording_and_a_warning_have_room(double? width, double? height)
    {
        var window = Show(width);
        window.Height = height ?? window.Height;
        await viewModel!.ToggleRecordingCommand.ExecuteAsync(null);
        capture.Emit(new byte[3200]);
        engines.Last!.Fail(new InvalidOperationException("ElevenLabs realtime error (input_error): " + string.Join(' ', Enumerable.Repeat("a long answer", 12))));
        Settle();
        ShouldFit(window);

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        Settle();
        viewModel.ShowsLoss.ShouldBeTrue();
        Controls(window).Select(c => c.Name).ShouldContain("Button Transcribe again");
        ShouldFit(window);
    }

    [AvaloniaFact]
    public async Task The_first_row_holds_still_on_the_way_to_herdr()
    {
        // The narrowest window, and the word on Record at its longest.
        var window = Show(400);
        await viewModel!.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Commit("Der Text.");
        Settle();
        engines.Last!.StopGate = new();
        herdr.Gate = new();
        var button = window.FindControl<Button>("HerdrButton")!;
        var width = button.Bounds.Width;
        var time = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == viewModel.RecordingTime && t.IsEffectivelyVisible);

        var sending = viewModel.SendToHerdrCommand.ExecuteAsync(null);
        Settle();
        viewModel.RecordButtonText.ShouldBe("Stopping");
        viewModel.HerdrButtonText.ShouldBe("Writing\u2026");
        button.Bounds.Width.ShouldBe(width);
        ShouldFit(window);
        time.Text = "1:23:45";
        Settle();
        time.TextLayout.Width.ShouldBeLessThanOrEqualTo(time.Bounds.Width + 0.5);

        engines.Last!.StopGate!.SetResult();
        await Task.Yield();
        Settle();
        viewModel.HerdrButtonText.ShouldBe("Sending\u2026");
        button.Bounds.Width.ShouldBe(width);

        herdr.Gate.SetResult();
        await sending;
        Settle();
        viewModel.HerdrButtonText.ShouldBe("Sent");
        button.Bounds.Width.ShouldBe(width);
    }

    [AvaloniaFact]
    public void Copy_and_the_note_under_it_end_at_the_same_edge_with_herdr_and_without()
    {
        var window = Show();
        double Right(string name)
        {
            var control = window.FindControl<Control>(name)!;
            return control.TranslatePoint(new Point(control.Bounds.Width, 0), window)!.Value.X;
        }

        var edge = Right("HerdrButton");
        viewModel!.HasHerdr = false;
        Settle();

        Right("CopyButton").ShouldBe(edge);
    }

    [AvaloniaFact]
    public void The_window_does_not_open_smaller_than_it_can_be()
    {
        var window = Show();

        window.Width.ShouldBeGreaterThanOrEqualTo(window.MinWidth);
        window.Height.ShouldBeGreaterThanOrEqualTo(window.MinHeight);
    }

    [AvaloniaFact]
    public void Every_control_that_shows_no_words_has_a_name()
    {
        // The three dots and the crosses: a screen reader would otherwise say "button".
        foreach (var button in Show().GetVisualDescendants().OfType<Button>().Where(b => b.TemplatedParent is null))
            (button.Content is string { Length: > 0 }
             || button.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text is { Length: > 0 })
             || Avalonia.Automation.AutomationProperties.GetName(button) is { Length: > 0 })
                .ShouldBeTrue(button.Name ?? "an unnamed button");
    }

    [AvaloniaFact]
    public void No_tooltip_opens_at_the_pointer()
    {
        // At the bottom of the screen it would open under it and take the click. Only Windows shows that.
        var explained = Show().GetVisualDescendants().OfType<Control>().Where(c => ToolTip.GetTip(c) is not null).ToList();

        explained.Count.ShouldBeGreaterThan(20);
        foreach (var control in explained)
        {
            ToolTip.GetPlacement(control).ShouldBe(PlacementMode.Top, control.Name);
            ToolTip.GetVerticalOffset(control).ShouldBeLessThan(0, control.Name);
        }
    }

    public void Dispose()
    {
        viewModel?.Shutdown();
        window?.Close();
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, null);

        TestDirectories.Delete(workspace);
    }
}
