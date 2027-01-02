using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mumblr.App.Files;
using Mumblr.Core.Documents;

namespace Mumblr.App.ViewModels;

/// <summary>Getting rid of recordings: one, the old ones, or all. Into the recycle bin, whichever it is.</summary>
public sealed partial class RecordingsViewModel
{
    private static readonly TimeSpan AWeek = TimeSpan.FromDays(7);

    /// <summary>What may go, in this folder. Only looked for when somebody wants to tidy up.</summary>
    private IReadOnlyList<StoredDictation> stored = [];

    /// <summary>A seam: the tests must not fill anybody's recycle bin.</summary>
    internal Action<IReadOnlyList<string>> Recycle { get; set; } = RecycleBin.Move;

    /// <summary>The choice is open, in the place of the footer.</summary>
    [ObservableProperty]
    private bool isTidyingUp;

    [ObservableProperty]
    private bool takesEverything;

    partial void OnTakesEverythingChanged(bool value)
    {
        OnPropertyChanged(string.Empty);
        TidyUpCommand.NotifyCanExecuteChanged();
    }

    public bool TakesOld
    {
        get => !TakesEverything;
        set => TakesEverything = !value;
    }

    /// <summary>One whose text is missing may be the only trace of what somebody has said, so it takes more than its age.</summary>
    private List<StoredDictation> Old => [.. OfAWeekAgo.Where(it => !it.IsMissingText)];

    private IEnumerable<StoredDictation> OfAWeekAgo => stored.Where(it => it.LastUsed < DateTime.Now - AWeek);

    private IReadOnlyList<StoredDictation> Chosen => TakesEverything ? stored : Old;

    public string OldAmount => Amount(Old);

    public string FullAmount => Amount(stored);

    /// <summary>In amber, and before anything else that is said about it.</summary>
    public string MissingWarning => TakesEverything ? stored.Count(it => it.IsMissingText) switch
    {
        0 => string.Empty,
        1 => "Text is missing from one of them. You can still transcribe it.",
        var count => $"Text is missing from {count} of them. You can still transcribe them.",
    } : string.Empty;

    public string WhatGoes
    {
        get
        {
            var staying = TakesEverything ? 0 : OfAWeekAgo.Count(it => it.IsMissingText);
            var empty = Chosen.Count(it => it.IsEmpty);
            return string.Join(' ', new[]
            {
                staying switch { 0 => "", 1 => "1 recording whose text is missing stays.", _ => $"{staying} recordings whose text is missing stay." },
                empty == 0 || empty == Chosen.Count ? "" : $"{Files(empty)} from windows where nothing was said {(empty == 1 ? "goes" : "go")} too.",
                "Audio, text and page go to the recycle bin. What is open in a window stays, and so does a page that was only typed.",
            }.Where(sentence => sentence.Length > 0));
        }
    }

    private static string Files(int empty) => empty == 1 ? "1 empty file" : $"{empty} empty files";

    /// <summary>The empty files are only worth a word when there is nothing else.</summary>
    private static string Count(IReadOnlyList<StoredDictation> which) => which.Count(it => !it.IsEmpty) switch
    {
        0 => Files(which.Count),
        1 => "1 recording",
        var count => $"{count} recordings",
    };

    private static string Stayed(IReadOnlyList<StoredDictation> which) =>
        $"{Count(which)} stayed, because {(Count(which).StartsWith("1 ", StringComparison.Ordinal) ? "it is" : "they are")} in use.";

    private static string Amount(IReadOnlyList<StoredDictation> which) => which.Count == 0 ? "None"
        : which.All(it => it.IsEmpty) ? Count(which)
        : $"{Count(which)}, {Size(which.Sum(it => it.Bytes))}";

    internal static string Size(long bytes) => bytes switch
    {
        < 1_000_000 => $"{Math.Max(1, bytes / 1000)} KB",
        < 1_000_000_000 => $"{bytes / 1_000_000} MB",
        _ => $"{bytes / 1e9:0.0} GB",
    };

    [RelayCommand]
    private async Task OpenTidyUpAsync()
    {
        Notice = string.Empty;
        TakesEverything = false;
        if (await LookForStoredAsync())
            IsTidyingUp = true;
    }

    private async Task<bool> LookForStoredAsync()
    {
        try
        {
            stored = await Task.Run(() => StoredDictation.In(Main.TargetDirectory, Main.DocumentPath));
        }
        catch (Exception ex)
        {
            Notice = $"The folder could not be read: {ex.Message}";
            return false;
        }

        OnPropertyChanged(string.Empty);
        TidyUpCommand.NotifyCanExecuteChanged();
        return true;
    }

    [RelayCommand]
    private void CancelTidyUp() => IsTidyingUp = false;

    private bool CanTidyUp => Chosen.Count > 0;

    [RelayCommand(CanExecute = nameof(CanTidyUp))]
    private async Task TidyUpAsync()
    {
        // What was counted, and nothing that has come since.
        var chosen = Chosen;
        IsTidyingUp = false;
        await PutAwayAsync(chosen);
    }

    [RelayCommand]
    private async Task DeleteAsync(RecordingRow row)
    {
        if (row.IsOurs || row.IsWorking)
            return;

        if (await Task.Run(() => StoredDictation.Read(row.Recording.MarkdownPath)) is { } it)
            await PutAwayAsync([it]);
        else
            await RefreshAsync();
    }

    /// <summary>Hundreds of them take a while, and nothing in the list can be touched until then.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Footer))]
    private bool isPuttingAway;

    private async Task PutAwayAsync(IReadOnlyList<StoredDictation> which)
    {
        if (IsPuttingAway)
            return;

        string said;
        IsPuttingAway = true;
        try
        {
            var left = await Task.Run(() => StoredDictation.PutAway(which, Recycle));
            var gone = which.Except(left).ToList();
            said = string.Join(' ', new[]
            {
                gone.Count == 0 ? "" : $"{Count(gone)} moved to the recycle bin.",
                left.Count == 0 ? "" : Stayed(left),
            }.Where(sentence => sentence.Length > 0));
        }
        catch (Exception ex)
        {
            var gone = which.Except(StoredDictation.StillThere(which)).ToList();
            said = $"{(gone.Count == 0 ? "That did not work." : $"{Count(gone)} moved to the recycle bin, then it stopped.")} {ex.Message}";
        }

        // First the list as it is now, and then its buttons again.
        try
        {
            await ReadAgainAsync();
        }
        finally
        {
            IsPuttingAway = false;
        }

        if (refreshAgain)
            await RefreshAsync();

        Notice = said;
        Main.PutAwayIsOver();
    }
}
