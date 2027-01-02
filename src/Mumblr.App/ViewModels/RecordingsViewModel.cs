using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mumblr.Core.Documents;

namespace Mumblr.App.ViewModels;

/// <summary>
/// The recordings in the folder of this window, and which of them are without their text. For finding one and
/// for fetching what is missing; reading and editing stay on the page.
/// </summary>
public sealed partial class RecordingsViewModel : ObservableObject
{
    private Task refreshing = Task.CompletedTask;
    private bool refreshAgain;
    private readonly Countdown noticeExpiry;

    internal RecordingsViewModel(MainViewModel main)
    {
        Main = main;
        noticeExpiry = new Countdown(TimeSpan.FromSeconds(6), () => Notice = string.Empty);
        main.PropertyChanged += OnMainChanged;
    }

    public MainViewModel Main { get; }

    /// <summary>Newest first.</summary>
    public ObservableCollection<RecordingRow> Rows { get; } = [];

    [ObservableProperty]
    private RecordingRow? selected;

    partial void OnSelectedChanged(RecordingRow? oldValue, RecordingRow? newValue)
    {
        if (oldValue is not null)
            oldValue.IsSelected = false;
        if (newValue is not null)
            newValue.IsSelected = true;
    }

    /// <summary>It has been looked for and there is nothing.</summary>
    [ObservableProperty]
    private bool isEmpty;

    /// <summary>What went wrong with the last thing somebody did here, or that it went well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Footer))]
    private string notice = string.Empty;

    /// <summary>Long enough to be read, and then the count is back.</summary>
    partial void OnNoticeChanged(string value)
    {
        if (value.Length > 0)
            noticeExpiry.Restart();
    }

    public string Footer => IsPuttingAway ? "Moving to the recycle bin" : Notice.Length > 0 ? Notice : Summary;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Footer))]
    private string summary = string.Empty;

    /// <summary>A take has ended, text has arrived, or the last words are in. Only while somebody has seen the list.</summary>
    private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (IsOnShow && e.PropertyName is nameof(MainViewModel.IsRecording) or nameof(MainViewModel.HasLoss))
            _ = RefreshAsync();
    }

    /// <summary>Set by the window.</summary>
    public bool IsOnShow { get; set; }

    /// <summary>
    /// What the folder looks like now. Asked for again in the meantime, it looks once more. While recordings are being
    /// put away that is afterwards: they are held for that, and would be listed as open in another window.
    /// </summary>
    public Task RefreshAsync()
    {
        if (!IsPuttingAway)
            return ReadAgainAsync();

        refreshAgain = true;
        return refreshing;
    }

    private Task ReadAgainAsync()
    {
        refreshAgain = true;
        return refreshing.IsCompleted ? refreshing = ReadAsync() : refreshing;
    }

    private async Task ReadAsync()
    {
        while (refreshAgain)
        {
            refreshAgain = false;
            try
            {
                Show(await Task.Run(() => Recording.In(Main.TargetDirectory, Main.DocumentPath)));
                if (IsTidyingUp)
                    await LookForStoredAsync();
            }
            catch (Exception ex)
            {
                Notice = $"The folder could not be read: {ex.Message}";
            }
        }
    }

    private void Show(IReadOnlyList<Recording> found)
    {
        var known = Rows.ToDictionary(row => row.Recording.MarkdownPath);
        var rows = found.Select(recording =>
        {
            if (!known.TryGetValue(recording.MarkdownPath, out var row))
                return new RecordingRow(Main, recording);

            row.Recording = recording;
            return row;
        }).ToList();

        // A list that is built again loses its place and what is selected, so only when it is another one.
        if (!rows.SequenceEqual(Rows))
        {
            var was = Selected;
            Rows.Clear();
            foreach (var row in rows)
                Rows.Add(row);
            Selected = rows.Contains(was!) ? was : null;
        }

        IsEmpty = rows.Count == 0;
        var missing = rows.Count(row => row.IsMissing);
        Summary = rows.Count switch { 0 => string.Empty, 1 => "1 recording", var count => $"{count} recordings" }
            + (missing > 0 ? $", {missing} with text missing" : string.Empty);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task TranscribeAgainAsync(RecordingRow row)
    {
        Notice = string.Empty;

        // Ours goes where it belongs on the page, and not only into the file.
        if (row.IsOurs)
        {
            await Main.TranscribeAgainCommand.ExecuteAsync(null);
            return;
        }

        if (row.IsWorking)
            return;

        row.Problem = string.Empty;
        row.IsWaiting = true;
        row.IsWorking = true;
        try
        {
            var result = await Main.FetchAsync(row.Recording.MarkdownPath, () => row.IsWaiting = false);
            row.Problem = result.Problem ?? string.Empty;
            await RefreshAsync();
            if (result.WasSilent)
                Notice = "No words were heard in what was missing.";
        }
        finally
        {
            row.IsWorking = false;
        }
    }

    [RelayCommand]
    private async Task PlayAsync(RecordingRow row)
    {
        try
        {
            Notice = string.Empty;
            await Main.PlayAsync(row.Recording);
        }
        catch (Exception ex)
        {
            Notice = $"The recording could not be opened: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task CopyAsync(RecordingRow row)
    {
        if (await ReadTextAsync(row) is { } text)
            Notice = await Main.CopyAsync(text) ? "Copied" : "Another program is holding the clipboard. Try Copy again.";
    }

    [RelayCommand]
    private async Task PutOnPageAsync(RecordingRow row)
    {
        if (await ReadTextAsync(row) is { } text)
            Notice = Main.PutOnPage(text) ? "It is at the end of the page." : "Not while you are recording or Claude is writing. Try again afterwards.";
    }

    [RelayCommand]
    private async Task MarkAsDoneAsync(RecordingRow row)
    {
        try
        {
            // Somebody may be fetching it over there, and would have the note of before come back.
            using var taken = DictationClaim.TryTake(row.Recording.MarkdownPath);
            if (taken is null)
            {
                Notice = "Another mumblr window has it open.";
                return;
            }

            // What is missing stays written down, for whoever changes their mind.
            var note = RecordingNote.Read(row.Recording.MarkdownPath) ?? new RecordingNote();
            (note with { Done = true }).Save(row.Recording.MarkdownPath);
            Notice = string.Empty;
            row.Problem = string.Empty;
        }
        catch (Exception ex)
        {
            Notice = $"That could not be written down: {ex.Message}";
        }

        await RefreshAsync();
    }

    private async Task<string?> ReadTextAsync(RecordingRow row)
    {
        try
        {
            return (await File.ReadAllTextAsync(row.Recording.RawPath)).Trim();
        }
        catch (Exception ex)
        {
            Notice = $"The text could not be read: {ex.Message}";
            return null;
        }
    }
}

/// <summary>One recording in the list.</summary>
public sealed partial class RecordingRow(MainViewModel main, Recording recording) : ObservableObject
{
    private Recording recording = recording;

    public Recording Recording
    {
        get => recording;
        set
        {
            recording = value;

            // Another window may have had more luck with it.
            if (value.Missing.Count == 0)
                Problem = string.Empty;

            // All of it is made from this.
            OnPropertyChanged(string.Empty);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsActions))]
    [NotifyPropertyChangedFor(nameof(OffersText))]
    [NotifyPropertyChangedFor(nameof(CanBeDeleted))]
    private bool isSelected;

    [ObservableProperty]
    private bool isWorking;

    /// <summary>Behind another one: they go one after the other.</summary>
    [ObservableProperty]
    private bool isWaiting;

    partial void OnIsWaitingChanged(bool value) => OnPropertyChanged(string.Empty);

    /// <summary>Why it did not work just now.</summary>
    [ObservableProperty]
    private string problem = string.Empty;

    partial void OnIsWorkingChanged(bool value) => OnPropertyChanged(string.Empty);

    partial void OnProblemChanged(string value) => OnPropertyChanged(string.Empty);

    /// <summary>The dictation of the window the list belongs to.</summary>
    public bool IsOurs => Recording.MarkdownPath == main.DocumentPath;

    private bool IsInUse => Recording.State == RecordingState.InUse && !IsWorking;

    /// <summary>A take is running, and that its text is not there yet is how it has to be.</summary>
    private bool IsBeingMade => IsOurs && main.IsRecording;

    public bool IsMissing => Recording.IsMissing && !IsBeingMade;

    /// <summary>In amber: the text is not there, and nobody is fetching it.</summary>
    public bool NeedsSomebody => IsMissing && !IsWorking && !(IsOurs && main.IsTranscribingAgain);

    public string When => Day(Recording.Started, DateTime.Now) + Recording.Started.ToString(", HH:mm");

    internal static string Day(DateTime day, DateTime now) =>
        day.Date == now.Date ? "Today"
        : day.Date == now.Date.AddDays(-1) ? "Yesterday"
        : day.Year == now.Year ? day.ToString("ddd d MMM")
        : day.ToString("d MMM yyyy");

    public string Length => Recording.Length switch
    {
        { TotalSeconds: < 0.1 } => string.Empty,
        { TotalHours: >= 1 } long_ => long_.ToString(@"h\:mm\:ss"),
        var short_ => short_.ToString(@"m\:ss"),
    };

    public string Beginning => Recording.Beginning;

    public bool HasText => Recording.HasText;

    /// <summary>For a screen reader, which would read out the name of this class.</summary>
    public string Name => string.Join(". ", new[] { $"{When}, {Length}", Status, Beginning }.Where(part => part.Length > 0).Select(part => part.TrimEnd('.')));

    /// <summary>Empty where everything is as it should be: then the words speak for themselves.</summary>
    public string Status
    {
        get
        {
            if (IsBeingMade)
                return "Recording now";
            if (IsWorking && IsWaiting)
                return "Waits for the one before it.";
            if (IsWorking || (IsOurs && IsMissing && main.IsTranscribingAgain))
                return "Transcribing it once more. A long one takes a while.";
            if (Problem.Length > 0)
                return Problem;

            return Recording.State switch
            {
                RecordingState.InUse => "Open in another window",
                RecordingState.Missing => "No text yet",
                RecordingState.MissingInPart => "Part of the text is missing",
                RecordingState.NoWords => "No words were heard in it",
                RecordingState.Done => HasText ? "Part of the text is missing, marked as done" : "No text, marked as done",
                _ => IsOurs ? "This window" : string.Empty,
            };
        }
    }

    public bool HasStatus => Status.Length > 0;

    /// <summary>What speech-to-text said when it happened.</summary>
    public string? Reason => Recording.Missing.Select(m => m.Reason).FirstOrDefault(reason => !string.IsNullOrWhiteSpace(reason));

    public bool ShowsActions => !IsInUse && (IsSelected || IsMissing || IsWorking);

    public string TranscribeTooltip => "Sends what is missing to ElevenLabs once more. The text goes "
        + (IsOurs ? "on your page, where it belongs. It can be undone." : "into the .raw.md of this recording.");

    /// <summary>Ours knows more than its file: where on the page the words go.</summary>
    public bool OffersTranscribing => IsOurs ? main.HasLoss : Recording.Missing.Count > 0;

    public bool CanTranscribe => IsOurs ? main.CanTranscribeAgain : !IsWorking;

    /// <summary>Not in one that only stands out because something is missing: what is offered there is about that.</summary>
    public bool OffersText => HasText && IsSelected;

    public bool HasAudio => Recording.Length > TimeSpan.Zero;

    public bool CanBeMarkedAsDone => IsMissing && !IsOurs && !IsWorking;

    /// <summary>Like the text, only in the one somebody has picked: next to Transcribe again it would be one slip away.</summary>
    public bool CanBeDeleted => IsSelected && !IsOurs && !IsWorking;

    public string DeleteTooltip => HasText
        ? "Moves its audio, its text and its page to the recycle bin"
        : "Moves its audio to the recycle bin. If you have typed on its page, that stays.";
}
