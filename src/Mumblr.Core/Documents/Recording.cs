using System.Globalization;
using System.Text.RegularExpressions;
using Mumblr.Core.Audio;

namespace Mumblr.Core.Documents;

public enum RecordingState
{
    Complete,

    /// <summary>Nothing of its text is there.</summary>
    Missing,

    /// <summary>Some of it is.</summary>
    MissingInPart,

    /// <summary>It was transcribed, and nobody had said anything.</summary>
    NoWords,

    /// <summary>Its text is missing, and somebody has said that it may be.</summary>
    Done,

    /// <summary>Another window is recording into it, or fetching its text.</summary>
    InUse,
}

/// <summary>A dictation in a folder, as its files tell it. Nobody has to have it open.</summary>
public sealed partial record Recording
{
    /// <summary>More than a tenth of a second. Less is no word, and ElevenLabs does not take it either.</summary>
    public const int LeastBytes = PcmFormat.BytesPerSecond / 10;

    /// <summary>Of the three files the one that may not be there. The others are named after it.</summary>
    public required string MarkdownPath { get; init; }

    public string WavPath => Path.ChangeExtension(MarkdownPath, ".wav");

    public string RawPath => Path.ChangeExtension(MarkdownPath, ".raw.md");

    public required DateTime Started { get; init; }

    /// <summary>Zero when there is no audio.</summary>
    public TimeSpan Length { get; init; }

    /// <summary>The first words, on one line. Empty as well when there is text that cannot be read right now.</summary>
    public string Beginning { get; init; } = string.Empty;

    public bool HasText { get; init; }

    public RecordingState State { get; init; }

    /// <summary>What there is to fetch, also of one that was marked as done.</summary>
    public IReadOnlyList<MissingStretch> Missing { get; init; } = [];

    public bool IsMissing => State is RecordingState.Missing or RecordingState.MissingInPart;

    [GeneratedRegex(@"^(dictated-(\d{8}-\d{6})(?:-\d+)?)\.(?:wav|raw\.md)$")]
    private static partial Regex Name();

    /// <summary>The recordings in a folder, newest first. What was only typed is no recording.</summary>
    /// <param name="ours">The dictation of the window that asks, which is no stranger's.</param>
    public static IReadOnlyList<Recording> In(string folder, string? ours = null) => Read(folder, "dictated-*", ours);

    /// <summary>
    /// How many are known to be without their text. Looks only at what has a note, so that a start in a folder with
    /// years of recordings costs nothing. One from before there were notes may simply have been silent.
    /// </summary>
    public static int CountMissing(string folder) => Read(folder, "dictated-*.missing.json", null).Count(r => r.IsMissing);

    private static IReadOnlyList<Recording> Read(string folder, string pattern, string? ours)
    {
        if (!Directory.Exists(folder))
            return [];

        return
        [
            .. Directory.EnumerateFiles(folder, pattern)
                .Select(path => Path.GetFileName(path).Replace(".missing.json", ".wav", StringComparison.Ordinal))
                .Select(name => Name().Match(name))
                .Where(match => match.Success)
                .Select(match => match.Groups[1].Value)
                .Distinct()
                .Select(name => Read(Path.Combine(folder, name + ".md"), ours))
                .OfType<Recording>()
                .OrderByDescending(r => r.Started)
                .ThenByDescending(r => r.MarkdownPath.Length)
                .ThenByDescending(r => r.MarkdownPath, StringComparer.Ordinal),
        ];
    }

    /// <summary>Null when there is neither audio nor text.</summary>
    public static Recording? Read(string markdownPath, string? ours = null)
    {
        var match = Name().Match(Path.GetFileNameWithoutExtension(markdownPath) + ".wav");
        if (!match.Success || !DateTime.TryParseExact(
                match.Groups[2].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var started))
            return null;

        var files = new Recording { MarkdownPath = markdownPath, Started = started };
        var bytes = WavWriter.DataBytesIn(files.WavPath);
        var hasText = new FileInfo(files.RawPath) is { Exists: true, Length: > 0 };
        if (bytes < LeastBytes && !hasText)
            return null;

        var note = RecordingNote.Read(markdownPath);
        IReadOnlyList<MissingStretch> missing =
            bytes < LeastBytes ? []
            : note?.Missing.Count > 0 ? [.. note.Missing.Where(m => m.From < bytes)]
            : !hasText ? [new MissingStretch(0, null, null)]
            : [];

        return files with
        {
            Length = TimeSpan.FromSeconds(bytes / (double)PcmFormat.BytesPerSecond),
            HasText = hasText,
            Beginning = hasText ? BeginningOf(files.RawPath) : string.Empty,
            Missing = missing,
            State = markdownPath != ours && IsOpenSomewhere(markdownPath) ? RecordingState.InUse
                : missing.Count == 0 ? RecordingState.Complete
                : note is { Done: true } ? RecordingState.Done
                : note is { NoWords: true, Missing.Count: 0 } ? RecordingState.NoWords
                : !hasText ? RecordingState.Missing
                : RecordingState.MissingInPart,
        };
    }

    internal static bool IsOpenSomewhere(string markdownPath) =>
        DictationClaim.IsTaken(markdownPath) || IsBeingWritten(Path.ChangeExtension(markdownPath, ".wav"));

    /// <summary>
    /// By a window that does not know about claims, or one on another computer. Windows says so; elsewhere a file can
    /// be opened by everybody.
    /// </summary>
    private static bool IsBeingWritten(string path)
    {
        const int sharingViolation = 0x20;
        try
        {
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read).Dispose();
            return false;
        }
        catch (Exception ex)
        {
            // Anything else is not about a window: a file that is only in the cloud, or none at all.
            return OperatingSystem.IsWindows() && (ex.HResult & 0xFFFF) == sharingViolation;
        }
    }

    private static string BeginningOf(string path)
    {
        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            var buffer = new char[300];
            var read = reader.ReadBlock(buffer);
            return string.Join(' ', new string(buffer, 0, read).Split(default(char[]), StringSplitOptions.RemoveEmptyEntries));
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }
}
