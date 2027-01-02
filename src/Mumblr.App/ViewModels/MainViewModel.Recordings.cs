using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mumblr.Core.Audio;
using Mumblr.Core.Commands;
using Mumblr.Core.Documents;
using Mumblr.Core.State;
using Mumblr.Core.Stt;

namespace Mumblr.App.ViewModels;

/// <param name="Problem">What went wrong, or null.</param>
/// <param name="WasSilent">It was transcribed, and there was not a word in it.</param>
internal sealed record FetchResult(string? Problem, bool WasSilent = false);

/// <summary>What the list of recordings needs from the window it belongs to: the key, the page and the clipboard.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Tells the other windows that this dictation has one.</summary>
    private DictationClaim? claim;

    private RecordingsViewModel? recordings;
    private int fetching;

    /// <summary>One for the life of the window: a recording that is being transcribed goes on when the list is closed.</summary>
    public RecordingsViewModel OpenRecordings() => recordings ??= new RecordingsViewModel(this);

    /// <summary>Somebody else's recording is on its way through ElevenLabs.</summary>
    internal bool IsFetching => fetching > 0;

    /// <summary>For the tests, which have to know that the answer is in.</summary>
    internal Task MissingSearch { get; private set; } = Task.CompletedTask;

    /// <summary>Once per start, and only where nothing else has been said: it has waited this long.</summary>
    private async Task LookForMissingAsync()
    {
        var folder = TargetDirectory;
        int count;
        try
        {
            count = await Task.Run(() => Recording.CountMissing(folder));
        }
        catch (Exception)
        {
            // A folder that cannot be read says so when something is written to it.
            return;
        }

        if (count == 0 || IsWarning || isClosing || machine.State != SessionState.Idle || recordingStart is not null)
            return;

        Inform($"Text is missing from {(count == 1 ? "a recording" : $"{count} recordings")} in this folder. See Recordings in the ... menu.");
    }

    /// <summary>
    /// The window closes in the middle of a take, and its last words were all it waited for. What did not come is
    /// written down, because nobody is there to be told.
    /// </summary>
    private void EndUnfinished(SttSession? its)
    {
        if (its is null)
            return;

        EndSession();
        var failure = its.Reported
            ?? (engineStop.IsFaulted ? engineStop.Exception!.GetBaseException().Message : null)
            ?? (!engineStop.IsCompleted || (!engineConnecting.IsCompleted && document?.RawText == its.RawBefore) ? ClosedTooEarly : null);
        if (failure is not null)
            LoseSession(its, failure);
    }

    private const string WaitForTheText = "A recording is being transcribed again. Update when its text is there.";

    private const string WaitForTheBin = "Recordings are being moved to the recycle bin. Update when that is done.";

    /// <summary>An update ends the process, and with it whatever is under way.</summary>
    private string? WhatAnUpdateWaitsFor =>
        IsTranscribingAgain || IsFetching ? WaitForTheText : recordings is { IsPuttingAway: true } ? WaitForTheBin : null;

    internal void PutAwayIsOver()
    {
        if (StatusMessage == WaitForTheBin)
            ClearCommandWarning();
    }

    /// <summary>An hour of sound is over a hundred megabytes, and ElevenLabs refuses too many at once.</summary>
    private readonly SemaphoreSlim oneAtATime = new(1);

    /// <summary>
    /// The text of a recording no window has open, into its own <c>.raw.md</c>. Each stretch is crossed out as soon as
    /// its text is on the disk, and not before: one that fails must neither be forgotten nor make the others be paid
    /// for twice.
    /// </summary>
    /// <param name="begins">It is its turn.</param>
    internal async Task<FetchResult> FetchAsync(string markdownPath, Action? begins = null)
    {
        using var taken = DictationClaim.TryTake(markdownPath);
        if (taken is null)
            return new("Another mumblr window has it open.");

        fetching++;
        var itsTurn = false;
        string? problem = null;
        string? unsaved = null;
        var (transcribed, heard) = (false, false);
        try
        {
            await oneAtATime.WaitAsync(rescueCancellation.Token);
            itsTurn = true;
            begins?.Invoke();

            // As it is now: another window may have been faster.
            var (recording, note) = await Task.Run(() => (Recording.Read(markdownPath, ours: markdownPath), RecordingNote.Read(markdownPath)));
            if (recording is null)
                return new("It is not there any more.");

            var options = SttSessionOptionsFactory.ForRecording(config, SttMode.Batch);
            var missing = recording.Missing.ToList();
            foreach (var stretch in recording.Missing)
            {
                try
                {
                    var pcm = await Task.Run(() => WavWriter.ReadPcm(recording.WavPath, stretch.From, stretch.To ?? long.MaxValue));
                    if (pcm.Length == 0)
                        throw new InvalidDataException("It is not in the audio file any more");

                    var words = postProcessor.Apply(
                        await engineFactory.CreateClipTranscriber().TranscribeAsync(pcm, options, rescueCancellation.Token)).Trim();
                    if (words.Length > 0)
                    {
                        await Task.Run(() => RawFile.AppendParagraph(recording.RawPath, words));
                        heard = true;
                    }

                    missing.Remove(stretch);
                    transcribed = true;
                }
                catch (Exception ex) when (!rescueCancellation.IsCancellationRequested)
                {
                    problem ??= $"It did not work yet. {Short(ex.Message)}";
                    continue;
                }

                unsaved = await SaveAsync();
            }

            if (unsaved is not null)
                unsaved = await SaveAsync();

            // Before anything else that went wrong: whoever tries again pays for it twice.
            if (unsaved is not null)
                problem = $"The text is in the .raw.md, but the note about it could not be saved, so it is still listed as missing. {unsaved}";

            async Task<string?> SaveAsync()
            {
                try
                {
                    await Task.Run(() => new RecordingNote
                    {
                        Missing = missing,
                        NoWords = missing.Count == 0 && !File.Exists(recording.RawPath),
                        Done = missing.Count > 0 && note is { Done: true },
                    }.Save(markdownPath));
                    return null;
                }
                catch (Exception ex)
                {
                    return Short(ex.Message);
                }
            }
        }
        catch (Exception ex)
        {
            problem = rescueCancellation.IsCancellationRequested ? "The window was closed." : $"It did not work yet. {Short(ex.Message)}";
        }
        finally
        {
            fetching--;
            if (itsTurn)
                oneAtATime.Release();
        }

        if (!IsFetching && StatusMessage == WaitForTheText)
            ClearCommandWarning();
        return new(problem, WasSilent: problem is null && transcribed && !heard);
    }

    /// <summary>At the end of the page, where it is in nobody's way. False while somebody is writing there.</summary>
    internal bool PutOnPage(string text)
    {
        if (document is null || !IsAtRest || IsSending || isClosing)
            return false;

        TryTakeOutsideChange();
        var before = editor.Text;
        ShowOnPage(
            new CommandLogItem
            {
                CommandText = "Put on the page",
                Status = CommandStatus.Succeeded,
                Response = "The recording is at the end of the page.",
            },
            before,
            string.IsNullOrWhiteSpace(before) ? text : $"{before.TrimEnd()}\n\n{text}");
        return true;
    }

    /// <summary>With the dictation note, if the page takes it along too.</summary>
    internal Task<bool> CopyAsync(string text) => editor.CopyToClipboardAsync(Outgoing(text));

    // ---------------------------------------------------------------- listening to one

    private string? playedCopy;

    /// <summary>
    /// In whatever this computer plays audio with. Ours is held open for the whole life of the window, so that
    /// nothing can come between two takes, and on Windows some players refuse such a file; they get a copy.
    /// </summary>
    internal async Task PlayAsync(Recording recording)
    {
        var path = recording.WavPath;
        if (recording.MarkdownPath == DocumentPath)
        {
            lock (wavGate)
                CheckpointWav();

            DropPlayedCopy();
            SweepPlayedCopies();
            var copy = Path.Combine(Directory.CreateTempSubdirectory(CopiesAreIn).FullName, Path.GetFileName(path));
            playedCopy = copy;
            await Task.Run(() =>
            {
                using var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var to = new FileStream(copy, FileMode.CreateNew, FileAccess.Write);
                from.CopyTo(to);
            });
            path = copy;
        }

        using var _ = OpenFile(path);
    }

    private void DropPlayedCopy()
    {
        if (playedCopy is null)
            return;

        try
        {
            Directory.Delete(Path.GetDirectoryName(playedCopy)!, recursive: true);
        }
        catch (Exception)
        {
            // It is still being played. SweepPlayedCopies gets it some other day.
        }

        playedCopy = null;
    }

    private const string CopiesAreIn = "mumblr-play-";

    /// <summary>The ones a player was still holding when their window closed. What somebody has said should not lie around.</summary>
    private static void SweepPlayedCopies()
    {
        foreach (var old in new DirectoryInfo(Path.GetTempPath()).EnumerateDirectories(CopiesAreIn + "*"))
        {
            try
            {
                if (old.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
                    old.Delete(recursive: true);
            }
            catch (Exception)
            {
                // Somebody else's, or still open.
            }
        }
    }
}
