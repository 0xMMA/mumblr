using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mumblr.Core.Audio;
using Mumblr.Core.Commands;
using Mumblr.Core.Documents;
using Mumblr.Core.State;
using Mumblr.Core.Stt;
using Mumblr.Core.Text;

namespace Mumblr.App.ViewModels;

/// <summary>
/// When speech-to-text gives out. What was said is in the WAV before anybody transcribes it, so nothing is lost
/// but the text - only, somebody who has talked for ten minutes does not know that. It is said at once, with the
/// way to the file, and the text can be fetched again.
/// </summary>
public partial class MainViewModel
{
    /// <summary>One session with speech-to-text: its stretch of the WAV, and the place its words go to.</summary>
    private sealed class SttSession(int take, long from)
    {
        /// <summary>A take has several when commands come between.</summary>
        public int Take { get; } = take;

        public long From { get; } = from;

        /// <summary>Set when it is over. Until then it is still being recorded.</summary>
        public long? To { get; set; }

        public bool HasAudio => To is not { } to || to - From >= Recording.LeastBytes;

        /// <summary>The disk did not take all of it.</summary>
        public bool IsPartial { get; set; }

        public required Passage Page { get; init; }

        public required Passage Raw { get; init; }

        public required string RawBefore { get; init; }

        /// <summary>Why its words did not come, or not all of them.</summary>
        public string? Failure { get; set; }

        /// <summary>The same as the backend said it, on its own thread and before this one knows.</summary>
        public volatile string? Reported;

        /// <summary>The second try, waiting for a moment in which nobody else is writing.</summary>
        public string? Words { get; set; }

        /// <summary>This session's own, so that a failure that arrives late is not put down to the next one.</summary>
        public Action<Exception>? OnFailed { get; set; }
    }

    /// <summary>The one running, or the last one.</summary>
    private SttSession? session;

    private int takes;

    /// <summary>In the order in which they were said.</summary>
    private readonly List<SttSession> lost = [];

    /// <summary>Fetched and on the page, but the disk did not take it. After the window it would be gone.</summary>
    private readonly List<SttSession> onThePageOnly = [];

    private readonly CancellationTokenSource rescueCancellation = new();
    private string lossReason = string.Empty;
    private string lossNote = string.Empty;
    private bool lossDismissed;
    private bool lossStands;

    /// <summary>The last packet did not get to the disk. Set on the capture thread.</summary>
    private volatile bool wavIsBroken;

    [ObservableProperty]
    private bool isTranscribingAgain;

    partial void OnIsTranscribingAgainChanged(bool value) => RefreshLoss();

    private bool SessionIsLost => session is { } current && lost.Contains(current);

    public bool HasLoss => lost.Count > 0;

    /// <summary>Not beside a take that goes well: there is nothing to be done about the last one until it is over.</summary>
    public bool ShowsLoss => HasLoss && !lossDismissed && (!IsRecording || SessionIsLost);

    /// <summary>The microphone is open and what it hears is being written down. A stop, or a cable, ends that first.</summary>
    private bool IsKeeping => IsListening && capture.IsCapturing && !wavIsBroken;

    public string LossTitle =>
        IsKeeping ? "Still recording. Your words are safe."
        : IsListening && wavIsBroken ? "Your words are not being kept."
        : lost.Any(l => l.IsPartial) ? "Part of your recording is safe."
        : lost.Count > 1 ? "Your recordings are safe."
        : "Your recording is safe.";

    public string LossText =>
        IsKeeping ? $"{ShortReason} Keep talking: it is all in the audio file, and the text can be fetched when you stop."
        : IsListening && wavIsBroken ? $"{ShortReason} The audio file cannot be written either. Stop here, and make room on the disk."
        : IsTranscribingAgain ? "Transcribing it once more. A long one takes a while."
        : lost.All(l => l.Words is not null) ? "Transcribed. It goes on the page as soon as nobody is writing there."
        : (lossStands ? "It did not work yet. " : string.Empty) + ShortReason + (lossNote.Length > 0 ? " " + lossNote : string.Empty);

    /// <summary>All of it, for the tooltip. What a server says can be a page long.</summary>
    public string LossReason => lossReason;

    private string ShortReason => Short(lossReason);

    internal static string Short(string reason) => AsSentence(reason.Length <= 160 ? reason : reason[..160].TrimEnd() + "...");

    private const string ClosedTooEarly = "mumblr was closed before the text was there";

    /// <summary>Its words are on the page, and nowhere else.</summary>
    private void KeepInMind(SttSession which)
    {
        if (!onThePageOnly.Contains(which))
            onThePageOnly.Add(which);
    }

    public string TranscribeAgainText => IsTranscribingAgain ? "Transcribing\u2026" : "Transcribe again";

    public bool CanTranscribeAgain => lost.Any(l => l.Words is null) && !IsTranscribingAgain && IsAtRest && !IsSending;

    /// <summary>Nobody is writing, and nobody is about to.</summary>
    private bool IsAtRest =>
        machine.State == SessionState.Idle && activeCommand is null && recordingStart is null;

    private void RefreshLoss()
    {
        OnPropertyChanged(nameof(HasLoss));
        OnPropertyChanged(nameof(ShowsLoss));
        OnPropertyChanged(nameof(LossTitle));
        OnPropertyChanged(nameof(LossText));
        OnPropertyChanged(nameof(LossReason));
        OnPropertyChanged(nameof(TranscribeAgainText));
        OnPropertyChanged(nameof(CanTranscribeAgain));
        OnPropertyChanged(nameof(PageHint));
        OnPropertyChanged(nameof(HasZenNotice));
    }

    /// <summary>A seam: a disk does not fill up when a test asks it to.</summary>
    internal Func<string, WavWriter> OpenWav { get; set; } = path => new WavWriter(path);

    private SttSession BeginSession()
    {
        EndSession();

        long from;
        lock (wavGate)
            from = wavWriter?.DataBytes ?? 0;

        var raw = document?.RawText ?? string.Empty;
        var begun = new SttSession(takes, from)
        {
            Page = new Passage(editor.Text[..Math.Clamp(insertOffset, 0, editor.Text.Length)]),
            Raw = new Passage(raw),
            RawBefore = raw,
        };
        begun.OnFailed = ex => OnEngineFailed(begun, ex);
        return session = begun;
    }

    /// <summary>The microphone is off, or belongs to a command, and the last words are in.</summary>
    private void EndSession()
    {
        if (session is not { To: null } current)
            return;

        lock (wavGate)
        {
            current.To = wavWriter?.DataBytes ?? 0;
            CheckpointWav();
        }

        if (document is { } said && said.RawText.StartsWith(current.RawBefore, StringComparison.Ordinal))
            current.Raw.Written = said.RawText[current.RawBefore.Length..];

        // It failed before anything was said. Then there is nothing to be safe.
        if (!current.HasAudio)
        {
            lost.Remove(current);
            onThePageOnly.Remove(current);
        }

        NoteWhatIsMissing();
        RefreshLoss();
    }

    /// <summary>
    /// Beside the recording, for whoever finds it when this window is gone: the list of recordings, here or in
    /// another window, next month.
    /// </summary>
    /// <param name="inDoubt">One that is still running. If mumblr crashes, nobody can say afterwards how far it got.</param>
    private void NoteWhatIsMissing(SttSession? inDoubt = null)
    {
        if (document is null)
            return;

        long spoken;
        lock (wavGate)
            spoken = wavWriter?.DataBytes ?? 0;

        var missing = lost.Union(onThePageOnly).ToList();
        if (inDoubt is not null && !missing.Contains(inDoubt))
            missing.Add(inDoubt);

        string? ReasonFor(SttSession which) =>
            which.Failure
            ?? (onThePageOnly.Contains(which) ? "The text could not be written to the disk" : null)
            ?? (which == inDoubt ? ClosedTooEarly : null);

        try
        {
            new RecordingNote
            {
                Missing = [.. missing.OrderBy(m => m.From).Select(m => new MissingStretch(m.From, m.To, ReasonFor(m)))],
                NoWords = missing.Count == 0 && spoken >= Recording.LeastBytes && !File.Exists(document.RawPath),
            }.Save(document.MarkdownPath);
        }
        catch (Exception)
        {
            // The disk. That something is missing is on the screen, and that there is no note changes nothing about it.
        }
    }

    private void LoseSession(SttSession? which, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            reason = "Speech-to-text failed and gave no reason";

        // The first one is the reason, and what comes after it only follows from it.
        if (which?.Failure is not null)
            return;
        if (which is not null)
            which.Failure = reason;

        // No audio to fall back on, so this is a failure like any other.
        if (which is not { HasAudio: true })
        {
            FailRecording(reason);
            return;
        }

        // One that arrives late is about the last take, and must not hold up this one.
        if (which.Take == takes)
            recordingFailure ??= reason;
        lost.Add(which);
        lossReason = reason;
        lossNote = string.Empty;
        lossStands = false;
        lossDismissed = false;

        lock (wavGate)
            CheckpointWav();

        NoteWhatIsMissing();
        RefreshLoss();
    }

    /// <summary>The take is over and what it is missing is on show, in place of a warning about it.</summary>
    private bool LossCoversFailure => recordingFailure is { } failure && lost.Any(l => l.Failure == failure);

    /// <summary>What was going to happen to the text and has not, because it is not all there.</summary>
    private bool NoteLoss(string note)
    {
        if (!LossCoversFailure)
            return false;

        lossNote = note;
        lossDismissed = false;
        RefreshLoss();
        return true;
    }

    /// <summary>Called with <see cref="wavGate"/> held.</summary>
    private void CheckpointWav()
    {
        try
        {
            wavWriter?.Checkpoint();
        }
        catch (Exception)
        {
            // The disk. The next write says so.
        }
    }

    /// <summary>
    /// On the capture thread. A disk that is full must not take the words with it that speech-to-text would
    /// still get.
    /// </summary>
    private void WriteWav(ReadOnlySpan<byte> pcm)
    {
        try
        {
            lock (wavGate)
                wavWriter?.Write(pcm);

            if (wavIsBroken)
            {
                wavIsBroken = false;
                Dispatcher.UIThread.Post(RefreshLoss);
            }
        }
        catch (Exception ex)
        {
            if (session is { } current)
                current.IsPartial = true;
            if (wavIsBroken)
                return;

            wavIsBroken = true;
            Dispatcher.UIThread.Post(() =>
            {
                Warn($"The audio file could not be written: {ex.Message}");
                RefreshLoss();
            });
        }
    }

    /// <summary>
    /// The whole stretch and not only its end: where exactly the words stopped is not known, and a sentence that
    /// is missing its middle is worse than one that is paid for twice.
    /// </summary>
    [RelayCommand]
    private async Task TranscribeAgainAsync()
    {
        if (!CanTranscribeAgain || document is null)
            return;

        EndSession();
        var path = document.WavPath;
        var options = SttSessionOptionsFactory.ForRecording(config, SttMode.Batch);
        lossNote = string.Empty;
        lossStands = false;
        lossDismissed = false;
        IsTranscribingAgain = true;
        string? failure = null;

        foreach (var missing in lost.Where(l => l.Words is null).ToList())
        {
            try
            {
                var pcm = await Task.Run(() => WavWriter.ReadPcm(path, missing.From, missing.To ?? missing.From));
                if (pcm.Length == 0)
                    throw new InvalidDataException("It is not in the audio file any more");

                var words = await engineFactory.CreateClipTranscriber().TranscribeAsync(pcm, options, rescueCancellation.Token);
                missing.Words = postProcessor.Apply(words).Trim();
            }
            catch (Exception) when (rescueCancellation.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // On to the next: one that will never work must not stand in front of the others.
                failure ??= ex.Message;
            }
        }

        if (failure is not null)
        {
            lossReason = failure;
            lossStands = true;
        }

        IsTranscribingAgain = false;
        PutBack();
    }

    /// <summary>
    /// Puts on the page what the second try has brought. Somebody may have begun the next take in the meantime,
    /// or given the text to Claude; then it waits until they are done.
    /// </summary>
    private void PutBack()
    {
        if (!IsAtRest || IsSending || isClosing)
            return;

        PutBackNow();
    }

    /// <summary>After whoever has just come to rest has said and written what it had to.</summary>
    private void PutBackSoon()
    {
        if (IsAtRest && lost.Any(l => l.Words is not null))
            Dispatcher.UIThread.Post(PutBack);
    }

    partial void OnIsSendingChanged(bool value)
    {
        RefreshLoss();
        PutBackSoon();
    }

    private void PutBackNow()
    {
        var found = lost.Where(l => l.Words is not null).ToList();
        if (found.Count == 0 || document is null)
            return;

        TryTakeOutsideChange();

        var before = editor.Text;
        var text = before;
        var mayBeThereTwice = false;
        foreach (var spoken in found)
        {
            var at = lost.IndexOf(spoken);
            var words = spoken.Words!;
            if (words.Length > 0)
            {
                var earlier = lost.Take(at).ToList();
                var later = lost.Skip(at + 1).ToList();

                // Not on a page that has been cleared since.
                mayBeThereTwice |= spoken.Page.Written.Length > 0 && !spoken.Page.IsIn(text) && !string.IsNullOrWhiteSpace(text);
                text = spoken.Page.Put(text, words, " ", earlier.Select(e => e.Page), later.Select(l => l.Page));
                try
                {
                    document.AmendRaw(spoken.Raw, words, earlier.Select(e => e.Raw), later.Select(l => l.Raw));
                    onThePageOnly.Remove(spoken);
                }
                catch (Exception ex)
                {
                    KeepInMind(spoken);
                    Warn($"The raw dictation file could not be written: {ex.Message}");
                }
            }

            lost.Remove(spoken);
        }

        // That it is being transcribed, when somebody wanted to update.
        ClearCommandWarning();
        NoteWhatIsMissing();
        RefreshLoss();

        if (text == before)
        {
            if (!IsWarning)
                Inform(found.All(f => f.Words!.Length == 0) ? "No words were heard in that recording." : "Transcribed again. It is all there.", isAMiss: true);
            return;
        }

        var entry = new CommandLogItem
        {
            CommandText = "Transcribe again",
            Status = CommandStatus.Succeeded,
            Response = mayBeThereTwice
                ? "Your recording is at the end of the page. What had arrived of it was changed since, so look for a part that is there twice."
                : "Your recording is on the page.",
        };
        ShowOnPage(entry, before, text);
        if (IsZen && !IsWarning)
            Inform($"Your recording is on the page. {GoesAlong}", isAMiss: true);
    }

    /// <summary>Text that came from a recording and not from whoever is at the keyboard. Can be undone like an edit.</summary>
    private void ShowOnPage(CommandLogItem entry, string before, string text)
    {
        Stand(entry, before, text);
        CommandLog.Insert(0, entry);

        // Somebody may be writing in the meantime.
        insertOffset = EditUndo.Follow(editor.CaretOffset, before, text);
        editor.Text = text;
        editor.CaretOffset = insertOffset;
        TryFlush();

        CurrentEdit = entry;
        IsEditCardOpen = !IsHistoryOpen;
        RefreshUndo();
        ExpireEditCard();
        UpdateCounters();
    }

    [RelayCommand]
    private void DismissLoss()
    {
        lossDismissed = true;
        ClearCommandWarning();
        RefreshLoss();
    }

    /// <summary>A seam: the tests must not open a window.</summary>
    internal Func<string, IDisposable?> ShowInFolder { get; set; } = path => Process.Start(
        OperatingSystem.IsWindows()
            ? new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
            : new ProcessStartInfo(Path.GetDirectoryName(path)!) { UseShellExecute = true });

    /// <summary>The folder with the recording picked out in it, for whoever started mumblr from the taskbar and never chose one.</summary>
    [RelayCommand]
    private void OpenFolder()
    {
        if (document is null)
            return;

        lock (wavGate)
            CheckpointWav();

        try
        {
            using var _ = ShowInFolder(File.Exists(document.WavPath) ? document.WavPath : document.MarkdownPath);
        }
        catch (Exception ex)
        {
            Warn($"The folder could not be opened: {ex.Message}");
        }
    }
}
