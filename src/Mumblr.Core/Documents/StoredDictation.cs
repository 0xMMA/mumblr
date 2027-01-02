using System.Globalization;
using System.Text.RegularExpressions;

namespace Mumblr.Core.Documents;

/// <summary>
/// What one dictation has left on the disk, for getting rid of it. Wider than <see cref="Recording"/>: a window that
/// was closed without a word is none, and has left an empty file all the same.
/// </summary>
public sealed partial record StoredDictation
{
    public required string MarkdownPath { get; init; }

    /// <summary>The audio first: if something stops half way, a text without its audio is the smaller loss, and one
    /// without its text would be listed as missing.</summary>
    public required IReadOnlyList<string> Files { get; init; }

    public long Bytes { get; init; }

    /// <summary>A window can be open for weeks, and the name only says when it was opened.</summary>
    public DateTime LastUsed { get; init; }

    /// <summary>Nothing was said and nothing was written.</summary>
    public bool IsEmpty { get; init; }

    /// <summary>It has words in it nobody has read yet.</summary>
    public bool IsMissingText { get; init; }

    [GeneratedRegex(@"^(dictated-(\d{8}-\d{6})(?:-\d+)?)\.(?:md|wav|raw\.md|missing\.json|missing\.json\.tmp)$")]
    private static partial Regex Name();

    /// <summary>
    /// Everything in a folder that may go: nothing that a window has open, and no page that was only typed. That one
    /// is in no list, so nobody who tidies up would know that it goes.
    /// </summary>
    /// <param name="ours">The dictation of the window that asks.</param>
    public static IReadOnlyList<StoredDictation> In(string folder, string? ours)
    {
        if (!Directory.Exists(folder))
            return [];

        return
        [
            .. Directory.EnumerateFiles(folder, "dictated-*")
                .Select(path => Name().Match(Path.GetFileName(path)))
                .Where(match => match.Success)
                .Select(match => Path.Combine(folder, match.Groups[1].Value + ".md"))
                .Distinct()
                .Where(path => path != ours && !Recording.IsOpenSomewhere(path))
                .Select(Read)
                .OfType<StoredDictation>(),
        ];
    }

    /// <summary>Null when nothing of it is there, or it is nothing that may go.</summary>
    public static StoredDictation? Read(string markdownPath)
    {
        var match = Name().Match(Path.GetFileName(markdownPath));
        if (!match.Success || !DateTime.TryParseExact(
                match.Groups[2].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var started))
            return null;

        // A note is no use of it: whoever marks one as done is through with it.
        var note = RecordingNote.PathFor(markdownPath);
        var used = Present(Path.ChangeExtension(markdownPath, ".wav"), Path.ChangeExtension(markdownPath, ".raw.md"), markdownPath);
        var files = used.Concat(Present(note, note + ".tmp")).ToList();
        if (files.Count == 0)
            return null;

        // With no word heard, what is on the page was typed. It stays then, also beside audio that goes: the list shows
        // nothing of it.
        var recording = Recording.Read(markdownPath, ours: markdownPath);
        if (recording is not { HasText: true } && files.Find(file => file.FullName == new FileInfo(markdownPath).FullName) is { Length: > 0 } typed)
        {
            if (recording is null)
                return null;

            files.Remove(typed);
        }

        return new StoredDictation
        {
            MarkdownPath = markdownPath,
            Files = [.. files.Select(file => file.FullName)],
            Bytes = files.Sum(file => file.Length),
            LastUsed = used.Select(file => file.LastWriteTime).Append(started).Max(),
            IsEmpty = recording is null,
            IsMissingText = recording is { IsMissing: true },
        };
    }

    private static List<FileInfo> Present(params string[] paths) => [.. paths.Select(path => new FileInfo(path)).Where(file => file.Exists)];

    /// <summary>
    /// All of a dictation or nothing of it: one that a window has taken, that a player has open or that somebody has used
    /// since it was looked at stays as it is.
    /// </summary>
    /// <param name="recycle">Gets every file at once, so that it can be taken back at once.</param>
    /// <returns>The ones that are still there.</returns>
    public static IReadOnlyList<StoredDictation> PutAway(IReadOnlyList<StoredDictation> which, Action<IReadOnlyList<string>> recycle)
    {
        var claims = new List<DictationClaim>();
        try
        {
            var files = new List<string>();
            foreach (var stored in which)
            {
                if (DictationClaim.TryTake(stored.MarkdownPath) is not { } claim)
                    continue;

                claims.Add(claim);

                // As it is now, and only if it still is what somebody has said may go.
                if (Read(stored.MarkdownPath) is { } now
                    && (now.IsEmpty, now.IsMissingText, now.LastUsed) == (stored.IsEmpty, stored.IsMissingText, stored.LastUsed)
                    && now.Files.All(IsFree))
                    files.AddRange(now.Files);
            }

            if (files.Count > 0)
                recycle(files);
        }
        finally
        {
            claims.ForEach(claim => claim.Dispose());
        }

        return StillThere(which);
    }

    public static IReadOnlyList<StoredDictation> StillThere(IReadOnlyList<StoredDictation> which) =>
        [.. which.Where(stored => stored.Files.Any(File.Exists))];

    private static bool IsFree(string path)
    {
        try
        {
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None).Dispose();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
