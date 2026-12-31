using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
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

        Keyterms = new(
            () => string.Join(Environment.NewLine, config().Keyterms),
            (was, now) => change(c => c.Keyterms = Merge(Lines(was), Lines(now), c.Keyterms)));
        Note = new(() => config().Copy.Note ?? string.Empty, (_, text) => change(c => c.Copy.Note = string.IsNullOrWhiteSpace(text) ? null : text.Trim()));
        RecordKey = Hotkey("Record and stop", keys => keys.ToggleRecording, (keys, chord) => keys.ToggleRecording = chord);
        CommandKey = Hotkey("Hold to tell Claude", keys => keys.CommandHoldKey, (keys, chord) => keys.CommandHoldKey = chord);
        CopyKey = Hotkey("Copy", keys => keys.Copy, (keys, chord) => keys.Copy = chord);
        UndoKey = Hotkey("Undo the last edit", keys => keys.RevertCommand, (keys, chord) => keys.RevertCommand = chord);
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

        if (removedReplacements.Count == 0 && !Replacements.Any(row => row.IsEdited))
            ReadReplacements();

        knownLanguages = [.. config().Stt.Languages ?? []];
        Languages.Clear();
        foreach (var code in knownLanguages)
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

        SaveReplacements();
    }

    /// <summary>
    /// A list as this window would have it, in a file where another one may have changed it since. What came or
    /// went over there has come or gone here too.
    /// </summary>
    private static List<string> Merge(IReadOnlyList<string> was, IReadOnlyList<string> now, IReadOnlyList<string>? file)
    {
        file ??= [];
        return
        [
            .. now.Where(item => file.Contains(item) || !was.Contains(item)),
            .. file.Where(item => !was.Contains(item) && !now.Contains(item)),
        ];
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

            var count = usable.Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var inBatch = KeytermPlanner.Plan(terms, KeytermLimits.Batch).Count;
            return sent < count
                ? $"{count} terms. Realtime takes {sent} of them, starting at the top, Batch {(inBatch < count ? inBatch : "all")}."
                : string.Empty;
        }
    }

    private static List<string> Lines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();

    /// <summary>With an empty one at the end to write the next into.</summary>
    public ObservableCollection<Replacement> Replacements { get; } = [];

    /// <summary>Taken out here and not yet out of the file.</summary>
    private readonly List<string> removedReplacements = [];

    [RelayCommand]
    private void RemoveReplacement(Replacement row)
    {
        Replacements.Remove(row);
        if (row.HeardBefore is { } gone && Replacements.All(other => other.HeardBefore != gone))
            removedReplacements.Add(gone);
        KeepAnEmptyRow();
        SaveReplacements();
    }

    private void ReadReplacements()
    {
        var file = config().Dictionary;
        // Rebuilt, the rows would lose the focus for nothing.
        if (Replacements.Count > 0 && Replacements.Where(row => !row.IsEmpty).Select(row => KeyValuePair.Create(row.Heard, row.Meant)).SequenceEqual(file))
            return;

        Replacements.Clear();
        foreach (var (heard, meant) in file)
            Replacements.Add(new(heard, meant, KeepAnEmptyRow));
        KeepAnEmptyRow();
    }

    private void KeepAnEmptyRow()
    {
        if (Replacements.Count == 0 || !Replacements[^1].IsEmpty)
            Replacements.Add(new(null, null, KeepAnEmptyRow));
    }

    /// <summary>
    /// Only the rows that were touched, each as its own change: the file may have more by now, and a value like a
    /// line break, which somebody wrote by hand, is not to be tidied up on the way.
    /// </summary>
    private void SaveReplacements()
    {
        List<(string? Was, KeyValuePair<string, string>? Now)> edits = [.. removedReplacements.Select(gone => ((string?)gone, (KeyValuePair<string, string>?)null))];
        removedReplacements.Clear();

        foreach (var row in Replacements.Where(row => row.IsEdited).ToList())
        {
            if (row.IsEmpty)
            {
                edits.Add((row.HeardBefore, null));
                row.Accept(null, null);
                continue;
            }

            // Half of one is not finished: with nothing on the right it would take the word out of every dictation.
            var heard = row.Heard.Trim();
            var meant = row.Meant == row.MeantBefore ? row.Meant : row.Meant.Trim();
            if (heard.Length == 0 || (meant.Length == 0 && row.Meant != row.MeantBefore))
                continue;

            edits.Add((row.HeardBefore, KeyValuePair.Create(heard, meant)));
            row.Accept(heard, meant);
        }

        // Accepted first, because saving can come back here as a refresh.
        if (edits.Count > 0)
            change(c => c.Dictionary = With(c.Dictionary, edits));
    }

    private static Dictionary<string, string> With(Dictionary<string, string> file, List<(string? Was, KeyValuePair<string, string>? Now)> edits)
    {
        var rows = file.ToList();
        foreach (var (was, now) in edits)
        {
            var place = was is null ? -1 : rows.FindIndex(row => row.Key == was);
            if (now is not { } written)
            {
                if (place >= 0)
                    rows.RemoveAt(place);
                continue;
            }

            if (place >= 0)
                rows[place] = written;
            else
                rows.Add(written);

            // Written down twice. The one from just now is the later thought.
            var kept = place >= 0 ? place : rows.Count - 1;
            rows = [.. rows.Where((row, i) => i == kept || !row.Key.Equals(written.Key, StringComparison.OrdinalIgnoreCase))];
        }

        return new(rows);
    }

    // ---------------------------------------------------------------- dictation

    /// <summary>What the language picker in the window offers.</summary>
    public ObservableCollection<string> Languages { get; } = [];

    public IReadOnlyList<string> MoreLanguages => Converters.LanguageCodes.Where(code => !Languages.Contains(code)).ToList();

    /// <summary>As the file had them when this window last read or wrote them.</summary>
    private List<string> knownLanguages = [];

    [RelayCommand]
    private void AddLanguage(string code)
    {
        if (Languages.Contains(code))
            return;

        Languages.Add(code);
        SaveLanguages();
    }

    [RelayCommand]
    private void RemoveLanguage(string code)
    {
        Languages.Remove(code);
        SaveLanguages();
    }

    private void SaveLanguages()
    {
        OnPropertyChanged(nameof(MoreLanguages));
        var (was, now) = (knownLanguages, Languages.ToList());
        knownLanguages = now;
        change(c => c.Stt.Languages = Merge(was, now, c.Stt.Languages));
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

    private readonly List<(string Action, TextSetting Key)> keys = [];

    /// <summary>Why the last ones typed are not in the file. The window shows them before it goes.</summary>
    public bool HasKeyProblem => keys.Any(entry => entry.Key.HasProblem);

    private TextSetting Hotkey(string action, Func<HotkeyConfig, string> read, Action<HotkeyConfig, string> write)
    {
        TextSetting setting = null!;
        setting = new(
            () => read(config().Hotkeys),
            (_, text) => change(c => write(c.Hotkeys, HotkeyDefinition.Parse(text).Text)),
            text => !HotkeyDefinition.TryParse(text, out var chord) ? "Write it like Ctrl+Alt+Space."
                // It would be gone from every other program.
                : (chord.Modifiers & ~HotkeyModifiers.Shift) == 0 ? "It needs Ctrl, Alt or Win in it."
                : keys.FirstOrDefault(other => other.Key != setting && IsSame(other.Key.Text, chord)) is { Action: { } taken } ? $"\u201C{taken}\u201D has it already."
                : null);
        keys.Add((action, setting));
        return setting;

        static bool IsSame(string text, HotkeyDefinition chord) =>
            HotkeyDefinition.TryParse(text, out var other) && (other.Modifiers, other.VirtualKey) == (chord.Modifiers, chord.VirtualKey);
    }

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
public sealed partial class TextSetting(Func<string> read, Action<string, string> write, Func<string, string?>? problemOf = null) : ObservableObject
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
        var was = known;
        known = Text;
        write(was, Text);
    }
}

/// <summary>What speech-to-text writes, and what is meant by it. Null for a row that is not in the file yet.</summary>
public sealed partial class Replacement(string? heardBefore, string? meantBefore, Action changed) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private string heard = heardBefore ?? string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private string meant = meantBefore ?? string.Empty;

    public string? HeardBefore { get; private set; } = heardBefore;
    public string? MeantBefore { get; private set; } = meantBefore;

    public bool IsEdited => Heard != (HeardBefore ?? string.Empty) || Meant != (MeantBefore ?? string.Empty);

    /// <summary>It is in the file like this now.</summary>
    internal void Accept(string? heardNow, string? meantNow)
    {
        (HeardBefore, MeantBefore) = (heardNow, meantNow);
        (Heard, Meant) = (heardNow ?? string.Empty, meantNow ?? string.Empty);
    }

    public bool IsEmpty => Heard.Length == 0 && Meant.Length == 0;

    partial void OnHeardChanged(string value) => changed();

    partial void OnMeantChanged(string value) => changed();
}
