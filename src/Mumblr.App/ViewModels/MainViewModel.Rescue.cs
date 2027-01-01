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

        public bool HasAudio => To is not { } to || to > From;

        public Passage Page { get; set; } = new(string.Empty);

        public Passage Raw { get; set; } = new(string.Empty);

        public string RawBefore { get; set; } = string.Empty;

        /// <summary>Why its words did not come, or not all of them.</summary>
        public string? Failure { get; set; }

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

    private readonly CancellationTokenSource rescueCancellation = new();
    private string lossReason = string.Empty;
    private string lossNote = string.Empty;
    private bool lossDismissed;
    private bool lossStands;
    private bool wavIsBroken;

    [ObservableProperty]
    private bool isTranscribingAgain;

    partial void OnIsTranscribingAgainChanged(bool value) => RefreshLoss();

    private bool SessionIsLost => session is { } current && lost.Contains(current);

    public bool HasLoss => lost.Count > 0;

    /// <summary>Not beside a take that goes well: there is nothing to be done about the last one until it is over.</summary>
    public bool ShowsLoss => HasLoss && !lossDismissed && (!IsRecording || SessionIsLost);

    public string LossTitle =>
        wavIsBroken ? IsRecording ? "Your words are not being kept." : "Part of your recording is safe."
        : IsRecording ? "Still recording. Your words are safe."
        : lost.Count > 1 ? "Your recordings are safe."
        : "Your recording is safe.";

    public string LossText =>
        IsRecording && wavIsBroken ? $"{AsSentence(lossReason)} The audio file cannot be written either. Stop here, and make room on the disk."
        : IsRecording ? $"{AsSentence(lossReason)} Keep talking: it is all in the audio file, and the text can be fetched when you stop."
        : lost.All(l => l.Words is not null) ? "Transcribed. It goes on the page as soon as Claude is done."
        : IsTranscribingAgain ? "Transcribing it once more. A long one takes a while."
        : (lossStands ? "It did not work yet. " : string.Empty) + AsSentence(lossReason) + (lossNote.Length > 0 ? " " + lossNote : string.Empty);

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
        OnPropertyChanged(nameof(TranscribeAgainText));
        OnPropertyChanged(nameof(CanTranscribeAgain));
        OnPropertyChanged(nameof(PageHint));
        OnPropertyChanged(nameof(HasZenNotice));
    }

    private SttSession BeginSession()
    {
        EndSession();

        long from;
        lock (wavGate)
            from = wavWriter?.DataBytes ?? 0;

        var begun = new SttSession(takes, from);
        begun.OnFailed = ex => OnEngineFailed(begun, ex);
        return session = begun;
    }

    /// <summary>Only once it is up: the page can still be typed on while it is connecting.</summary>
    private void PlaceSession(SttSession begun)
    {
        begun.Page = new Passage(editor.Text[..Math.Clamp(insertOffset, 0, editor.Text.Length)]);
        begun.RawBefore = document?.RawText ?? string.Empty;
        begun.Raw = new Passage(begun.RawBefore);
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
            lost.Remove(current);

        RefreshLoss();
    }

    private void LoseSession(SttSession? which, string reason)
    {
        // No audio to fall back on, so this is a failure like any other.
        if (which is not { HasAudio: true })
        {
            FailRecording(reason);
            return;
        }

        which.Failure ??= reason;

        // One that arrives late is about the last take, and must not hold up this one.
        if (which.Take == takes)
            recordingFailure ??= reason;
        if (!lost.Contains(which))
            lost.Add(which);

        lossReason = which.Failure;
        lossNote = string.Empty;
        lossStands = false;
        lossDismissed = false;

        lock (wavGate)
            CheckpointWav();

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
        }
        catch (Exception ex)
        {
            if (wavIsBroken)
                return;

            wavIsBroken = true;
            Dispatcher.UIThread.Post(() => Warn($"The audio file could not be written: {ex.Message}"));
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
        IsTranscribingAgain = true;

        try
        {
            foreach (var missing in lost.Where(l => l.Words is null).ToList())
            {
                var pcm = await Task.Run(() => WavWriter.ReadPcm(path, missing.From, missing.To ?? missing.From));
                var words = await engineFactory.CreateClipTranscriber().TranscribeAsync(pcm, options, rescueCancellation.Token);
                missing.Words = postProcessor.Apply(words).Trim();
            }
        }
        catch (Exception ex)
        {
            lossReason = ex.Message;
            lossStands = true;
            lossDismissed = false;
        }
        finally
        {
            IsTranscribingAgain = false;
        }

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

        // The last one first: each remembers the page as it was when it began, and the ones before it change that.
        var before = editor.Text;
        var text = before;
        foreach (var spoken in found.Where(f => f.Words!.Length > 0).Reverse())
        {
            text = spoken.Page.Put(text, spoken.Words!, " ");
            try
            {
                document.AmendRaw(spoken.Raw, spoken.Words!);
            }
            catch (Exception ex)
            {
                Warn($"The raw dictation file could not be written: {ex.Message}");
            }
        }

        lost.RemoveAll(found.Contains);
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
            Response = "Your recording is on the page.",
        };
        Stand(entry, before, text);
        CommandLog.Insert(0, entry);

        editor.Text = text;
        insertOffset = text.Length;
        TryFlush();

        CurrentEdit = entry;
        IsEditCardOpen = !IsHistoryOpen;
        RefreshUndo();
        ExpireEditCard();
        UpdateCounters();
        if (IsZen && !IsWarning)
            Inform($"Your recording is on the page. {GoesAlong}", isAMiss: true);
    }

    [RelayCommand]
    private void DismissLoss()
    {
        lossDismissed = true;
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
