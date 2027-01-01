using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Mumblr.Core.Audio;
using Mumblr.Core.Commands;
using Mumblr.Core.Documents;
using Mumblr.Core.State;
using Mumblr.Core.Stt;

namespace Mumblr.App.ViewModels;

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

        Inform(count == 1
            ? "A recording in this folder has no text yet. See Recordings in the ... menu."
            : $"{count} recordings in this folder have no text yet. See Recordings in the ... menu.");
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
        if (!its.HasAudio)
            return;

        var failure = its.Reported
            ?? (engineStop.IsFaulted ? engineStop.Exception!.GetBaseException().Message : null)
            ?? (!engineStop.IsCompleted ? "The window was closed before the text was there" : null)
            ?? (!engineConnecting.IsCompleted && document?.RawText == its.RawBefore ? "The window was closed before ElevenLabs had answered" : null);
        if (failure is not null)
            LoseSession(its, failure);
    }

    /// <summary>
    /// The text of a recording no window has open, into its own <c>.raw.md</c>. Each stretch is crossed out as soon as
    /// it is there, so that one that fails does not make the others be paid for twice.
    /// </summary>
    /// <returns>What went wrong, or null.</returns>
    internal async Task<string?> FetchAsync(string markdownPath)
    {
        using var taken = DictationClaim.TryTake(markdownPath);
        if (taken is null)
            return "Another mumblr window has it open.";

        fetching++;
        string? failure = null;
        try
        {
            // As it is now: another window may have been faster.
            var recording = await Task.Run(() => Recording.Read(markdownPath, ours: markdownPath));
            if (recording is null)
                return "It is not there any more.";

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
                    missing.Remove(stretch);
                    await Task.Run(() =>
                    {
                        if (words.Length > 0)
                            RawFile.AppendParagraph(recording.RawPath, words);
                        new RecordingNote { Missing = missing, NoWords = missing.Count == 0 && !File.Exists(recording.RawPath) }.Save(markdownPath);
                    });
                }
                catch (Exception ex)
                {
                    failure ??= rescueCancellation.IsCancellationRequested ? "The window was closed." : AsSentence(ex.Message);
                    if (rescueCancellation.IsCancellationRequested)
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            failure = AsSentence(ex.Message);
        }
        finally
        {
            fetching--;
        }

        // That it is being transcribed, when somebody wanted to update.
        if (!IsFetching)
            ClearCommandWarning();
        return failure;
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
            var copy = Path.Combine(Directory.CreateTempSubdirectory("mumblr-").FullName, Path.GetFileName(path));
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
            // It is still being played. The temporary files are cleared by the system some day.
        }

        playedCopy = null;
    }
}
