using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mumblr.App.ViewModels;
using Mumblr.App.Views;
using Mumblr.Core.Config;
using Mumblr.Core.Stt;

namespace Mumblr.App.Tests;

/// <summary>The settings window, and that what is changed in it is in the file and in the next take.</summary>
[Collection(ApiKeyCollection.Name)]
public sealed class SettingsTests : IDisposable
{
    private readonly string workspace = Path.Combine(Path.GetTempPath(), $"mumblr-settings-{Guid.NewGuid():N}");
    private readonly FakeSttEngineFactory engines = new();
    private readonly FakeHotkeyService hotkeys = new();
    private readonly FakeClaudeRunner claude = new();
    private readonly FakeHerdr herdr = new() { Installed = true };
    private readonly ConfigStore store;
    private readonly MainWindow window;
    private readonly MainViewModel viewModel;

    public SettingsTests()
    {
        Directory.CreateDirectory(workspace);
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, "test-key");
        store = new ConfigStore(Path.Combine(workspace, "config.json"));
        AnotherWindowWrites(c =>
        {
            c.MicrophoneDeviceId = "dev-1";
            c.Hotkeys.Enabled = true;
            c.Keyterms = ["Aspire", "herdr"];
            c.Dictionary = new() { ["cloud code"] = "Claude Code", ["\u00E4hm"] = "" };
        });

        window = new MainWindow();
        viewModel = new MainViewModel(
            workspace, window, store, new FakeDeviceEnumerator(), new FakeCapture(), hotkeys, claude, engines, new FakeUpdateService(),
            skills: new FakeSkills(), fileWatcherFactory: (_, _, _) => new NoWatcher(), herdr: herdr);
        window.DataContext = viewModel;
        window.Show();
        viewModel.Initialize();
    }

    /// <summary>What is in the file, read by nobody who was there when it was written.</summary>
    private MumblrConfig File => new ConfigStore(Path.Combine(workspace, "config.json")).Load();

    private void AnotherWindowWrites(Action<MumblrConfig> change)
    {
        var other = new ConfigStore(Path.Combine(workspace, "config.json"));
        var theirs = other.Load();
        change(theirs);
        other.Save(theirs);
    }

    private async Task SettleAsync()
    {
        for (var i = 0; i < 8; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();
        }
    }

    // ---------------------------------------------------------------- words

    [AvaloniaFact]
    public async Task Keyterms_are_lines_and_go_along_with_the_next_take()
    {
        var settings = viewModel.OpenSettings();
        settings.Keyterms.Text.ShouldBe($"Aspire{Environment.NewLine}herdr");

        settings.Keyterms.Text = "Wichtigstes\n\n  Vertical Slice \nWichtigstes\r\nherdr";
        settings.Save();

        File.Keyterms.ShouldBe(["Wichtigstes", "Vertical Slice", "herdr"]);
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        engines.Last!.Options!.Keyterms.ShouldBe(["Wichtigstes", "Vertical Slice", "herdr"]);
    }

    [AvaloniaFact]
    public void Keyterms_that_will_not_be_sent_are_named()
    {
        var settings = viewModel.OpenSettings();
        settings.KeytermsNotice.ShouldBeEmpty();

        settings.Keyterms.Text = "gut\na<b\neins zwei drei vier fünf sechs";
        settings.KeytermsNotice.ShouldStartWith("Left out, because ElevenLabs does not take them: a<b, eins zwei drei vier fünf sechs.");

        settings.Keyterms.Text = string.Join('\n', Enumerable.Range(1, 130).Select(i => $"T{i}"));
        settings.KeytermsNotice.ShouldBe("130 terms. Realtime listens for the first 100 all the time, and looks up the others when it hears something like them.");

        settings.Keyterms.Text = string.Join('\n', Enumerable.Range(1, 1300).Select(i => $"T{i}"));
        settings.KeytermsNotice.ShouldEndWith("when it hears something like them. Batch takes the first 1000.");

        settings.Keyterms.Text = string.Join('\n', Enumerable.Range(1, 10_101).Select(i => $"T{i}"));
        settings.KeytermsNotice.ShouldBe("10101 terms. Realtime takes 10100 of them, starting at the top, Batch 1000.");

        // Somebody who stayed with the older model. It has no library.
        settings.Keyterms.Text = string.Join('\n', Enumerable.Range(1, 131).Select(i => $"T{i}"));
        var said = new List<string?>();
        settings.PropertyChanged += (_, e) => said.Add(e.PropertyName);
        AnotherWindowWrites(c => c.Stt.RealtimeModel = "scribe_v2_realtime");
        viewModel.OnConfigFileChanged();
        said.ShouldContain(nameof(settings.KeytermsNotice));
        settings.KeytermsNotice.ShouldBe("131 terms. Realtime takes 100 of them, starting at the top, Batch all.");
    }

    [AvaloniaFact]
    public async Task A_replacement_counts_from_the_next_words_on()
    {
        var settings = viewModel.OpenSettings();
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);

        settings.Replacements[^1].IsEmpty.ShouldBeTrue("there is always a row to write the next into");
        settings.Replacements[^1].Heard = "mambler";
        settings.Replacements[^2].Meant = "mumblr";
        settings.Replacements[^1].IsEmpty.ShouldBeTrue();
        settings.Save();

        File.Dictionary.ShouldBe(new Dictionary<string, string> { ["cloud code"] = "Claude Code", ["\u00E4hm"] = "", ["mambler"] = "mumblr" });
        engines.Last!.Commit("Das ist mambler.");
        await SettleAsync();
        window.Text.ShouldBe("Das ist mumblr.");
    }

    [AvaloniaFact]
    public void Half_a_replacement_does_not_take_the_word_out_of_every_dictation()
    {
        var settings = viewModel.OpenSettings();

        settings.Replacements[^1].Heard = "mambler";
        settings.Save();

        // The second one was written into the file like that.
        File.Dictionary.Keys.ShouldBe(["cloud code", "\u00E4hm"]);
    }

    [AvaloniaFact]
    public void A_replacement_written_by_hand_is_left_as_it_is()
    {
        AnotherWindowWrites(c => c.Dictionary = new() { ["neue zeile"] = "\n", ["punkt"] = "- ", ["mambler"] = "mumbler" });
        viewModel.OnConfigFileChanged();
        var settings = viewModel.OpenSettings();

        settings.Replacements[2].Meant = "mumblr ";
        settings.Replacements[1].Heard = "strich";
        settings.Save();

        File.Dictionary.ShouldBe(new Dictionary<string, string> { ["neue zeile"] = "\n", ["strich"] = "- ", ["mambler"] = "mumblr" });
    }

    [AvaloniaFact]
    public void The_same_word_twice_waits_until_one_of_them_is_gone()
    {
        var settings = viewModel.OpenSettings();
        settings.Replacements[^1].Heard = "Cloud Code";
        settings.Replacements[^2].Meant = "Claude";
        settings.Save();
        settings.ReplacementsNotice.ShouldStartWith("\u201CCloud Code\u201D is there twice.");
        File.Dictionary["cloud code"].ShouldBe("Claude Code");

        settings.RemoveReplacementCommand.Execute(settings.Replacements[0]);

        settings.ReplacementsNotice.ShouldBeEmpty();
        File.Dictionary.ShouldBe(new Dictionary<string, string> { ["\u00E4hm"] = "", ["Cloud Code"] = "Claude" });
    }

    [AvaloniaFact]
    public void A_double_that_is_taken_back_leaves_what_was_there()
    {
        var settings = viewModel.OpenSettings();
        settings.Replacements[^1].Heard = "cloud code";
        settings.Replacements[^2].Meant = "Claude";
        settings.Save();

        settings.RemoveReplacementCommand.Execute(settings.Replacements[^2]);

        File.Dictionary.ShouldBe(new Dictionary<string, string> { ["cloud code"] = "Claude Code", ["\u00E4hm"] = "" });
    }

    [AvaloniaFact]
    public void Two_replacements_can_trade_their_words()
    {
        AnotherWindowWrites(c => c.Dictionary = new() { ["aa"] = "x", ["bb"] = "y" });
        viewModel.OnConfigFileChanged();
        var settings = viewModel.OpenSettings();

        settings.Replacements[0].Heard = "bb";
        settings.Save();
        settings.Replacements[1].Heard = "aa";
        settings.Save();

        File.Dictionary.ShouldBe(new Dictionary<string, string> { ["bb"] = "x", ["aa"] = "y" });
        settings.Replacements.Count(row => !row.IsEmpty).ShouldBe(2);
    }

    [AvaloniaFact]
    public void A_keyterm_with_a_space_in_the_file_can_be_removed()
    {
        AnotherWindowWrites(c => c.Keyterms = ["Aspire ", "herdr"]);
        viewModel.OnConfigFileChanged();
        var settings = viewModel.OpenSettings();

        settings.Keyterms.Text = "herdr";
        settings.Save();

        File.Keyterms.ShouldBe(["herdr"]);
    }

    [AvaloniaFact]
    public void A_row_that_was_emptied_is_gone()
    {
        var settings = viewModel.OpenSettings();

        settings.Replacements[0].Heard = settings.Replacements[0].Meant = "";
        settings.Save();

        File.Dictionary.Keys.ShouldBe(["\u00E4hm"]);
    }

    [AvaloniaFact]
    public void A_new_row_can_be_removed_as_soon_as_there_is_something_in_it()
    {
        var row = viewModel.OpenSettings().Replacements[^1];
        var told = new List<string?>();
        row.PropertyChanged += (_, e) => told.Add(e.PropertyName);

        row.Heard = "x";

        told.ShouldContain(nameof(Replacement.IsEmpty));
    }

    [AvaloniaFact]
    public void A_replacement_can_be_removed()
    {
        var settings = viewModel.OpenSettings();

        settings.RemoveReplacementCommand.Execute(settings.Replacements[0]);

        File.Dictionary.Keys.ShouldBe(["\u00E4hm"]);
    }

    // ---------------------------------------------------------------- the rest

    [AvaloniaFact]
    public void A_tick_and_a_choice_are_saved_at_once()
    {
        var settings = viewModel.OpenSettings();

        settings.PressesEnter = true;
        settings.LeavesOutFillers = false;
        settings.Model = "sonnet";
        settings.Effort = "low";
        settings.Languages.ShouldBe(["de", "en"]);
        settings.AddLanguageCommand.Execute("fr");
        settings.MoreLanguages.ShouldNotContain("fr");
        settings.RemoveLanguageCommand.Execute("en");

        var file = File;
        file.Zen.PressEnter.ShouldBeTrue();
        file.Stt.NoVerbatim.ShouldBeFalse();
        file.Claude.ResolveModel().ShouldBe("sonnet");
        file.Claude.ResolveEffort().ShouldBe("low");
        file.Stt.Languages.ShouldBe(["de", "fr"]);
        viewModel.Languages.ShouldBe([MainViewModel.AutoLanguage, "de", "fr"]);
        viewModel.IsZen = true;
        viewModel.PressesEnter.ShouldBeTrue();
    }

    [AvaloniaFact]
    public void Opening_them_changes_nothing()
    {
        AnotherWindowWrites(c => c.Claude.Model = "claude-opus-5-6");
        viewModel.OnConfigFileChanged();
        var before = System.IO.File.ReadAllText(store.ConfigPath);
        var written = System.IO.File.GetLastWriteTimeUtc(store.ConfigPath);

        var settingsWindow = window.ShowSettings()!;
        var settings = (SettingsViewModel)settingsWindow.DataContext!;
        settings.Model.ShouldBe("claude-opus-5-6");
        settings.Models.ShouldContain("claude-opus-5-6");
        var tabs = settingsWindow.FindControl<TabControl>("Tabs")!;
        for (var i = 0; i < tabs.Items.Count; i++)
        {
            tabs.SelectedIndex = i;
            Dispatcher.UIThread.RunJobs();
        }

        settingsWindow.Close();

        System.IO.File.ReadAllText(store.ConfigPath).ShouldBe(before);
        System.IO.File.GetLastWriteTimeUtc(store.ConfigPath).ShouldBe(written);
    }

    [AvaloniaFact]
    public async Task An_empty_wording_is_the_shipped_one()
    {
        var settings = viewModel.OpenSettings();
        settings.Note.Text = "Dictated:";
        settings.Save();
        File.Copy.Note.ShouldBe("Dictated:");
        window.Text = "Hallo";
        await viewModel.SendToHerdrCommand.ExecuteAsync(null);
        herdr.Pasted.ShouldBe(["Dictated:\n\nHallo"]);

        settings.Note.Text = " ";
        settings.Save();
        File.Copy.Note.ShouldBeNull();
        File.Copy.ResolveNote().ShouldBe(CopyConfig.DefaultNote);
    }

    [AvaloniaTheory]
    [InlineData("quatsch", "Write it like Ctrl+Alt+Space.")]
    [InlineData("", "Write it like Ctrl+Alt+Space.")]
    [InlineData("Space", "It needs Ctrl, Alt or Win in it.")]
    [InlineData("Shift+A", "It needs Ctrl, Alt or Win in it.")]
    public void A_key_that_is_none_is_said_and_not_saved(string typed, string problem)
    {
        var settings = viewModel.OpenSettings();
        var starts = hotkeys.Starts;

        settings.RecordKey.Text = typed;
        settings.RecordKey.HasProblem.ShouldBeFalse("nobody is done typing yet");
        settings.Save();

        settings.RecordKey.Problem.ShouldBe(problem);
        File.Hotkeys.ToggleRecording.ShouldBe("Ctrl+Alt+Space");
        hotkeys.Starts.ShouldBe(starts);
    }

    [AvaloniaFact]
    public void Two_actions_cannot_have_the_same_key_but_can_trade()
    {
        var settings = viewModel.OpenSettings();
        var (record, copy, starts) = (settings.RecordKey.Text, settings.CopyKey.Text, hotkeys.Starts);

        settings.RecordKey.Text = "Alt+Ctrl+c";
        settings.Save();
        settings.RecordKey.Problem.ShouldBe("\u201CCopy\u201D has it already.");
        File.Hotkeys.ToggleRecording.ShouldBe(record);

        settings.CopyKey.Text = record;
        settings.Save();
        settings.RecordKey.HasProblem.ShouldBeFalse();
        hotkeys.Starts.ShouldBe(starts + 1, "in between both would have been the same");
        File.Hotkeys.ToggleRecording.ShouldBe(copy);
        File.Hotkeys.Copy.ShouldBe(record);
    }

    [AvaloniaFact]
    public async Task A_complaint_about_a_key_ends_with_the_key()
    {
        var settings = viewModel.OpenSettings();
        hotkeys.StartRefusal = "Ctrl+Shift+F9 is already taken by another application (Record).";
        settings.RecordKey.Text = "Ctrl+Shift+F9";
        settings.Save();
        await SettleAsync();
        viewModel.IsWarning.ShouldBeTrue();

        hotkeys.StartRefusal = null;
        settings.RecordKey.Text = "Ctrl+Shift+F8";
        settings.Save();
        await SettleAsync();

        viewModel.IsWarning.ShouldBeFalse();
    }

    [AvaloniaFact]
    public void A_new_key_works_at_once()
    {
        var settings = viewModel.OpenSettings();
        var starts = hotkeys.Starts;

        settings.RecordKey.Text = "ctrl + shift + f9";
        settings.Save();

        File.Hotkeys.ToggleRecording.ShouldBe("Ctrl+Shift+F9");
        hotkeys.Starts.ShouldBe(starts + 1);
        hotkeys.Started!.ToggleRecording.ShouldBe("Ctrl+Shift+F9");
        viewModel.RecordButtonTooltip.ShouldContain("Ctrl+Shift+F9");
    }

    [AvaloniaFact]
    public async Task A_new_key_waits_while_one_is_held_down()
    {
        var settings = viewModel.OpenSettings();
        hotkeys.PressCommandKey();
        await SettleAsync();
        var starts = hotkeys.Starts;

        settings.RecordKey.Text = "Ctrl+Shift+F9";
        settings.Save();
        hotkeys.Starts.ShouldBe(starts);

        hotkeys.ReleaseCommandKey();
        await SettleAsync();
        claude.Calls.Count.ShouldBeLessThanOrEqualTo(1);
        for (var i = 0; i < 20 && hotkeys.Starts == starts; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            await SettleAsync();
        }

        hotkeys.Started!.ToggleRecording.ShouldBe("Ctrl+Shift+F9");
    }

    // ---------------------------------------------------------------- two at the file

    [AvaloniaFact]
    public void Another_window_is_followed_and_what_is_being_typed_stays()
    {
        var settings = viewModel.OpenSettings();
        settings.Keyterms.Text = "gerade getippt";

        AnotherWindowWrites(c =>
        {
            c.Keyterms = ["von drüben"];
            c.Dictionary = new() { ["drüben"] = "dort" };
            c.Copy.Note = "Von drüben:";
            c.Zen.PressEnter = true;
        });
        viewModel.OnConfigFileChanged();

        settings.Keyterms.Text.ShouldBe("gerade getippt");
        settings.Note.Text.ShouldBe("Von drüben:");
        settings.Replacements[0].Heard.ShouldBe("drüben");
        settings.PressesEnter.ShouldBeTrue();

        settings.Save();
        File.Keyterms.ShouldBe(["gerade getippt", "von drüben"]);
        File.Dictionary.ShouldBe(new Dictionary<string, string> { ["drüben"] = "dort" });
    }

    [AvaloniaFact]
    public async Task What_two_windows_add_and_remove_is_all_in_the_file()
    {
        // This one is recording, so it has not read what the other one did.
        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        var settings = viewModel.OpenSettings();
        AnotherWindowWrites(c =>
        {
            c.Keyterms = ["herdr", "drüben"];
            c.Dictionary["drüben"] = "dort";
            c.Dictionary.Remove("\u00E4hm");
            c.Stt.Languages = ["de", "en", "it"];
        });
        viewModel.OnConfigFileChanged();

        settings.Keyterms.Text += "\nhier";
        settings.Replacements[^1].Heard = "hier";
        settings.Replacements[^2].Meant = "da";
        settings.AddLanguageCommand.Execute("fr");
        settings.RemoveLanguageCommand.Execute("en");
        settings.Save();

        File.Keyterms.ShouldBe(["herdr", "hier", "drüben"]);
        File.Dictionary.ShouldBe(new Dictionary<string, string> { ["cloud code"] = "Claude Code", ["drüben"] = "dort", ["hier"] = "da" });
        File.Stt.Languages.ShouldBe(["de", "fr", "it"]);

        await viewModel.ToggleRecordingCommand.ExecuteAsync(null);
        await SettleAsync();
        settings.Languages.ShouldBe(["de", "fr", "it"]);
        settings.Replacements.Select(row => row.Heard).ShouldBe(["cloud code", "drüben", "hier", ""]);
    }

    [AvaloniaFact]
    public void Half_a_replacement_survives_a_change_from_another_window()
    {
        var settings = viewModel.OpenSettings();
        settings.Replacements[^1].Heard = "mambler";

        AnotherWindowWrites(c => c.Dictionary["drüben"] = "dort");
        viewModel.OnConfigFileChanged();

        settings.Replacements[^2].Heard.ShouldBe("mambler");
        settings.Replacements[^2].Meant = "mumblr";
        settings.Save();
        File.Dictionary.Keys.ShouldBe(["cloud code", "\u00E4hm", "drüben", "mambler"]);
    }

    [AvaloniaFact]
    public void A_change_that_has_not_been_read_yet_is_not_written_over()
    {
        var settings = viewModel.OpenSettings();
        AnotherWindowWrites(c => c.Dictionary = new() { ["drüben"] = "dort" });

        settings.Keyterms.Text = "neu";
        settings.Save();

        File.Keyterms.ShouldBe(["neu"]);
        File.Dictionary.ShouldBe(new Dictionary<string, string> { ["drüben"] = "dort" });
    }

    [AvaloniaFact]
    public void A_broken_file_is_left_as_it_is_and_the_window_says_so()
    {
        System.IO.File.WriteAllText(store.ConfigPath, "{ \"keyterms\": [ \"a\" ");
        viewModel.OnConfigFileChanged();
        var settings = viewModel.OpenSettings();

        settings.Keyterms.Text = "neu";
        settings.Save();

        System.IO.File.ReadAllText(store.ConfigPath).ShouldBe("{ \"keyterms\": [ \"a\" ");
        settings.Main.IsWarning.ShouldBeTrue();
    }

    // ---------------------------------------------------------------- the window

    [AvaloniaFact]
    public void Closing_it_is_enough_to_save_what_was_typed()
    {
        var settingsWindow = window.ShowSettings()!;
        window.ShowSettings().ShouldBeSameAs(settingsWindow, "one is enough");
        Dispatcher.UIThread.RunJobs();
        var box = settingsWindow.FindControl<TextBox>("Keyterms")!;
        box.Focus();
        box.SelectAll();
        settingsWindow.KeyTextInput("Neues Wort");
        File.Keyterms.ShouldBe(["Aspire", "herdr"]);

        settingsWindow.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);

        settingsWindow.IsVisible.ShouldBeFalse();
        File.Keyterms.ShouldBe(["Neues Wort"]);
        window.ShowSettings().ShouldNotBeSameAs(settingsWindow);
    }

    [AvaloniaFact]
    public void It_does_not_close_over_a_key_that_was_not_saved()
    {
        var settingsWindow = window.ShowSettings()!;
        var settings = (SettingsViewModel)settingsWindow.DataContext!;
        settings.UndoKey.Text = "Strg+Alt+R";

        settingsWindow.Close();
        settingsWindow.IsVisible.ShouldBeTrue();
        settings.UndoKey.HasProblem.ShouldBeTrue();
        ((TabItem)settingsWindow.FindControl<TabControl>("Tabs")!.SelectedItem!).Header.ShouldBe("Hotkeys");

        // Gone on to another tab by now, and it was said behind that.
        settings.CopyKey.Text = "Strg+C";
        settingsWindow.FindControl<TabControl>("Tabs")!.SelectedIndex = 4;
        settingsWindow.Close();
        settingsWindow.IsVisible.ShouldBeTrue();

        settingsWindow.Close();
        settingsWindow.IsVisible.ShouldBeFalse("it has been seen");
    }

    [AvaloniaFact]
    public void Once_closed_it_no_longer_listens()
    {
        var settingsWindow = window.ShowSettings()!;
        var settings = (SettingsViewModel)settingsWindow.DataContext!;
        settingsWindow.Close();

        AnotherWindowWrites(c => c.Zen.PressEnter = true);
        viewModel.OnConfigFileChanged();

        settings.PressesEnter.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Only_a_choice_from_the_open_list_adds_a_language()
    {
        var settingsWindow = window.ShowSettings()!;
        settingsWindow.FindControl<TabControl>("Tabs")!.SelectedIndex = 1;
        await SettleAsync();
        var box = settingsWindow.FindControl<ComboBox>("AddLanguage")!;
        var middle = box.TranslatePoint(new Point(20, box.Bounds.Height / 2), settingsWindow)!.Value;
        box.Focus();

        settingsWindow.KeyTextInput("p");
        settingsWindow.MouseWheel(middle, new Vector(0, -1));
        await SettleAsync();
        File.Stt.Languages.ShouldBe(["de", "en"]);

        void Press(PhysicalKey key)
        {
            settingsWindow.KeyPressQwerty(key, RawInputModifiers.None);
            settingsWindow.KeyReleaseQwerty(key, RawInputModifiers.None);
        }

        Press(PhysicalKey.ArrowDown);
        await SettleAsync();
        box.IsDropDownOpen.ShouldBeTrue();
        Press(PhysicalKey.Escape);
        await SettleAsync();
        settingsWindow.IsVisible.ShouldBeTrue("Escape was for the list");
        File.Stt.Languages.ShouldBe(["de", "en"]);

        Press(PhysicalKey.ArrowDown);
        await SettleAsync();
        // The box takes letters that follow each other for one word.
        await Task.Delay(1200, TestContext.Current.CancellationToken);
        settingsWindow.KeyTextInput("p");
        await SettleAsync();
        box.SelectedItem.ShouldBe("pl");
        Press(PhysicalKey.Escape);
        await SettleAsync();
        box.SelectedItem.ShouldBeNull();
        File.Stt.Languages.ShouldBe(["de", "en"]);

        Press(PhysicalKey.ArrowDown);
        await SettleAsync();
        Press(PhysicalKey.ArrowDown);
        Press(PhysicalKey.ArrowDown);
        Press(PhysicalKey.Enter);
        await SettleAsync();
        File.Stt.Languages.Count.ShouldBe(3);
        box.SelectedItem.ShouldBeNull();
    }

    [AvaloniaFact]
    public void So_is_going_on_to_the_next_field()
    {
        var settingsWindow = window.ShowSettings()!;
        Dispatcher.UIThread.RunJobs();
        var box = settingsWindow.FindControl<TextBox>("Keyterms")!;
        box.Focus();
        box.SelectAll();
        settingsWindow.KeyTextInput("Neues Wort");

        settingsWindow.GetVisualDescendants().OfType<TextBox>().First(other => other != box).Focus();

        File.Keyterms.ShouldBe(["Neues Wort"]);
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData(400.0)]
    public void Nothing_in_it_is_cut_off(double? width)
    {
        var settingsWindow = window.ShowSettings()!;
        if (width is { } narrow)
            settingsWindow.Width = narrow;
        // Everything that can be said is being said.
        var settings = (SettingsViewModel)settingsWindow.DataContext!;
        foreach (var key in new[] { settings.RecordKey, settings.CommandKey, settings.CopyKey, settings.UndoKey })
            key.Text = "quatsch";
        settings.Save();

        var tabs = settingsWindow.FindControl<TabControl>("Tabs")!;
        for (var i = 0; i < tabs.Items.Count; i++)
        {
            tabs.SelectedIndex = i;
            Dispatcher.UIThread.RunJobs();
            settingsWindow.UpdateLayout();
            var shown = settingsWindow.GetVisualDescendants().OfType<Control>()
                .Where(c => c is Button or ComboBox or CheckBox or TextBox or TextBlock or TabItem && c.IsEffectivelyVisible && c.TemplatedParent is null or TabItem).ToList();
            shown.Count.ShouldBeGreaterThan(8);
            foreach (var control in shown)
            {
                var left = control.TranslatePoint(default, settingsWindow)!.Value.X;
                left.ShouldBeGreaterThanOrEqualTo(0, $"{i}: {control.Name} {(control as TextBlock)?.Text}");
                (left + control.Bounds.Width).ShouldBeLessThanOrEqualTo(settingsWindow.ClientSize.Width, $"{i}: {control.Name} {(control as TextBlock)?.Text}");
                if (control is TextBlock { TextTrimming: var trimming, TextWrapping: Avalonia.Media.TextWrapping.NoWrap } text && trimming == Avalonia.Media.TextTrimming.None)
                    text.TextLayout.Width.ShouldBeLessThanOrEqualTo(text.Bounds.Width + 0.5, text.Text);
            }
        }
    }

    public void Dispose()
    {
        viewModel.Shutdown();
        window.Close();
        Environment.SetEnvironmentVariable(ApiKeyProvider.PrimaryVariable, null);

        TestDirectories.Delete(workspace);
    }
}
