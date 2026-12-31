using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mumblr.Core.Config;
using Mumblr.Core.Hotkeys;
using Mumblr.Core.Text;

namespace Mumblr.App.ViewModels;

/// <summary>
/// The part of the settings file somebody wants to change without knowing JSON. A tick or a choice is saved at
/// once, a text when the user is done with it (<see cref="Save"/>). There is nothing to confirm and nothing to
/// lose by closing.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly Func<MumblrConfig> config;
    private readonly Action<Action<MumblrConfig>> change;
    private readonly List<TextSetting> texts;
    private bool isRefreshing;

    internal SettingsViewModel(MainViewModel main, Func<MumblrConfig> config, Action<Action<MumblrConfig>> change)
    {
        (Main, this.config, this.change) = (main, config, change);

        Keyterms = new(() => string.Join(Environment.NewLine, config().Keyterms), text => change(c => c.Keyterms = Lines(text)));
        Note = new(() => config().Copy.Note ?? string.Empty, text => change(c => c.Copy.Note = string.IsNullOrWhiteSpace(text) ? null : text.Trim()));
        RecordKey = Hotkey(keys => keys.ToggleRecording, (keys, chord) => keys.ToggleRecording = chord);
        CommandKey = Hotkey(keys => keys.CommandHoldKey, (keys, chord) => keys.CommandHoldKey = chord);
        CopyKey = Hotkey(keys => keys.Copy, (keys, chord) => keys.Copy = chord);
        UndoKey = Hotkey(keys => keys.RevertCommand, (keys, chord) => keys.RevertCommand = chord);
        texts = [Keyterms, Note, RecordKey, CommandKey, CopyKey, UndoKey];

        Keyterms.PropertyChanged += (_, _) => OnPropertyChanged(nameof(KeytermsNotice));
        Refresh();
        main.ConfigChanged += Refresh;
    }

    /// <summary>For what the window has a switch for as well.</summary>
    public MainViewModel Main { get; }

    public void Dispose() => Main.ConfigChanged -= Refresh;

    /// <summary>
    /// The file has moved on, by another window or an editor. What is being typed here stays: it is newer.
    /// </summary>
    public void Refresh()
    {
        isRefreshing = true;
        foreach (var text in texts)
            text.Refresh();

        if (TypedReplacements().SequenceEqual(knownReplacements))
            ReadReplacements();

        Languages.Clear();
        foreach (var code in config().Stt.Languages ?? [])
            Languages.Add(code);
        OnPropertyChanged(nameof(MoreLanguages));

        LeavesOutFillers = config().Stt.NoVerbatim;
        PressesEnter = config().Zen.PressEnter;

        // The lists first: a box whose value is not in its list shows nothing.
        OnPropertyChanged(nameof(Models));
        OnPropertyChanged(nameof(Efforts));
        Model = config().Claude.ResolveModel();
        Effort = config().Claude.ResolveEffort();
        isRefreshing = false;
    }

    /// <summary>The user has gone on to the next field, to another window, or is closing this one.</summary>
    public void Save()
    {
        foreach (var text in texts)
            text.Save();

        var typed = TypedReplacements();
        if (typed.SequenceEqual(knownReplacements))
            return;

        // First, because saving can come back here as a refresh.
        knownReplacements = typed;
        change(c => c.Dictionary = new(typed));
    }

    // ---------------------------------------------------------------- words

    /// <summary>One to a line. The order is the priority, and a list somebody has elsewhere can be pasted.</summary>
    public TextSetting Keyterms { get; }

    /// <summary>What will not be sent, while it can still be changed. Left out without a word it would look as if it did not help.</summary>
    public string KeytermsNotice
    {
        get
        {
            var terms = Lines(Keyterms.Text);
            var limits = KeytermLimits.Realtime;
            var usable = terms.Where(term => term.Length <= limits.MaxTermLength && KeytermPlanner.IsAcceptable(term)).ToList();
            var sent = KeytermPlanner.Plan(terms, limits).Count;

            if (terms.Except(usable).ToList() is { Count: > 0 } refused)
                return $"Left out, because ElevenLabs does not take them: {string.Join(", ", refused.Take(3))}{(refused.Count > 3 ? $" and {refused.Count - 3} more" : string.Empty)}. "
                       + $"A term has at most {KeytermPlanner.MaxWords} words and {limits.MaxTermLength} characters, and none of < > {{ }} [ ] \\";

            return usable.Distinct(StringComparer.OrdinalIgnoreCase).Count() is var count && sent < count
                ? $"{count} terms. Realtime takes the first {sent} of them, Batch all."
                : string.Empty;
        }
    }

    private static List<string> Lines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();

    /// <summary>With an empty one at the end to write the next into.</summary>
    public ObservableCollection<Replacement> Replacements { get; } = [];

    /// <summary>What the file had when it was last read or written here; anything else in the rows has been typed.</summary>
    private List<KeyValuePair<string, string>> knownReplacements = [];

    /// <summary>Written into the file with nothing on the right side, which takes the word out of every dictation.</summary>
    private HashSet<string> leftOut = [];

    [RelayCommand]
    private void RemoveReplacement(Replacement row)
    {
        Replacements.Remove(row);
        KeepAnEmptyRow();
        Save();
    }

    private void ReadReplacements()
    {
        Replacements.Clear();
        foreach (var (heard, meant) in config().Dictionary)
            Replacements.Add(new(heard, meant, KeepAnEmptyRow));
        KeepAnEmptyRow();
        leftOut = [.. config().Dictionary.Where(row => string.IsNullOrWhiteSpace(row.Value)).Select(row => row.Key.Trim())];
        knownReplacements = TypedReplacements();
    }

    private void KeepAnEmptyRow()
    {
        if (Replacements.Count == 0 || !Replacements[^1].IsEmpty)
            Replacements.Add(new(string.Empty, string.Empty, KeepAnEmptyRow));
    }

    /// <summary>A row with nothing on its right side is not finished, unless the file had it like that.</summary>
    private List<KeyValuePair<string, string>> TypedReplacements() =>
        Replacements
            .Select(row => KeyValuePair.Create(row.Heard.Trim(), row.Meant.Trim()))
            .Where(row => row.Key.Length > 0 && (row.Value.Length > 0 || leftOut.Contains(row.Key)))
            // Written down twice. The lower one is the later thought.
            .GroupBy(row => row.Key).Select(same => same.Last())
            .ToList();

    // ---------------------------------------------------------------- dictation

    /// <summary>What the language picker in the window offers.</summary>
    public ObservableCollection<string> Languages { get; } = [];

    public IReadOnlyList<string> MoreLanguages => Converters.LanguageCodes.Where(code => !Languages.Contains(code)).ToList();

    /// <summary>The box that adds one. A choice is a click in there, and it is empty again afterwards.</summary>
    [ObservableProperty]
    private string? addedLanguage;

    partial void OnAddedLanguageChanged(string? value)
    {
        if (value is null)
            return;

        Languages.Add(value);
        SaveLanguages();

        // Not from inside the box's own change.
        Dispatcher.UIThread.Post(() =>
        {
            AddedLanguage = null;
            OnPropertyChanged(nameof(MoreLanguages));
        });
    }

    [RelayCommand]
    private void RemoveLanguage(string code)
    {
        Languages.Remove(code);
        OnPropertyChanged(nameof(MoreLanguages));
        SaveLanguages();
    }

    private void SaveLanguages()
    {
        var codes = Languages.ToList();
        change(c => c.Stt.Languages = codes);
    }

    [ObservableProperty]
    private bool leavesOutFillers;

    partial void OnLeavesOutFillersChanged(bool value) => Set(c => c.Stt.NoVerbatim = value);

    /// <summary>Empty for the shipped one, which the field shows in its place.</summary>
    public TextSetting Note { get; }

    public string ShippedNote => CopyConfig.DefaultNote;

    // ---------------------------------------------------------------- Zen mode

    [ObservableProperty]
    private bool pressesEnter;

    partial void OnPressesEnterChanged(bool value) => Set(c => c.Zen.PressEnter = value);

    // ---------------------------------------------------------------- hotkeys

    public TextSetting RecordKey { get; }
    public TextSetting CommandKey { get; }
    public TextSetting CopyKey { get; }
    public TextSetting UndoKey { get; }

    private TextSetting Hotkey(Func<HotkeyConfig, string> read, Action<HotkeyConfig, string> write) => new(
        () => read(config().Hotkeys),
        text => change(c => write(c.Hotkeys, HotkeyDefinition.Parse(text).Text)),
        text => !HotkeyDefinition.TryParse(text, out var chord) ? "Write it like Ctrl+Alt+Space."
            // It would be gone from every other program.
            : (chord.Modifiers & ~HotkeyModifiers.Shift) == 0 ? "It needs Ctrl, Alt or Win in it."
            : null);

    // ---------------------------------------------------------------- Claude

    public IReadOnlyList<string> Models => WithOwn(["opus", "sonnet", "haiku", "fable"], config().Claude.ResolveModel());

    public IReadOnlyList<string> Efforts => WithOwn(["low", "medium", "high", "xhigh", "max"], config().Claude.ResolveEffort());

    [ObservableProperty]
    private string? model;

    [ObservableProperty]
    private string? effort;

    // A box whose list is being replaced says null in between.
    partial void OnModelChanged(string? value)
    {
        if (value is not null)
            Set(c => c.Claude.Model = value);
    }

    partial void OnEffortChanged(string? value)
    {
        if (value is not null)
            Set(c => c.Claude.Effort = value);
    }

    /// <summary>What was typed into the file is a choice like the others.</summary>
    private static List<string> WithOwn(List<string> known, string own) => known.Contains(own) ? known : [own, .. known];

    private void Set(Action<MumblrConfig> what)
    {
        if (!isRefreshing)
            change(what);
    }
}

/// <summary>One text out of the settings: what the file says, and what is being typed over it.</summary>
public sealed partial class TextSetting(Func<string> read, Action<string> write, Func<string, string?>? problemOf = null) : ObservableObject
{
    private string known = string.Empty;

    [ObservableProperty]
    private string text = string.Empty;

    /// <summary>Why it was not saved. Said when the user is done with it, not at the first letter.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    private string? problem;

    public bool HasProblem => Problem is not null;

    partial void OnTextChanged(string value) => Problem = null;

    internal void Refresh()
    {
        if (Text == known)
            Text = known = read();
    }

    internal void Save()
    {
        if (Text == known)
            return;

        Problem = problemOf?.Invoke(Text);
        if (HasProblem)
            return;

        // First, because saving can come back here as a refresh.
        known = Text;
        write(Text);
    }
}

/// <summary>What speech-to-text writes, and what is meant by it.</summary>
public sealed partial class Replacement(string heard, string meant, Action changed) : ObservableObject
{
    [ObservableProperty]
    private string heard = heard;

    [ObservableProperty]
    private string meant = meant;

    public bool IsEmpty => Heard.Length == 0 && Meant.Length == 0;

    partial void OnHeardChanged(string value) => changed();

    partial void OnMeantChanged(string value) => changed();
}
