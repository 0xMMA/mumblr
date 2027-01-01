using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mumblr.Core.Documents;

/// <summary>A stretch of a recording whose text has not come, in bytes of sound.</summary>
/// <param name="To">Null when it goes on to the end: it was still being recorded when this was written down.</param>
/// <param name="Reason">What speech-to-text said.</param>
public sealed record MissingStretch(long From, long? To, string? Reason);

/// <summary>
/// What is not as it should be with a recording, in a file beside it: <c>dictated-&lt;timestamp&gt;.missing.json</c>.
/// It outlives the window, so that the text can be fetched next month as well. A recording with its text has none,
/// except while it is being made: nobody writes anything down after a crash.
/// </summary>
public sealed record RecordingNote
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        WriteIndented = true,
    };

    public IReadOnlyList<MissingStretch> Missing { get; init; } = [];

    /// <summary>It was transcribed and there was nothing in it.</summary>
    public bool NoWords { get; init; }

    /// <summary>Somebody has said that it may stay without its text.</summary>
    public bool Done { get; init; }

    private bool IsEmpty => Missing is not { Count: > 0 } && !NoWords && !Done;

    public static string PathFor(string markdownPath) => Path.ChangeExtension(markdownPath, ".missing.json");

    /// <summary>Null when there is none.</summary>
    public static RecordingNote? Read(string markdownPath)
    {
        var path = PathFor(markdownPath);
        if (!File.Exists(path))
            return null;

        try
        {
            // In nobody's way: the window it belongs to may want to write it at this moment.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (JsonSerializer.Deserialize<RecordingNote>(file, Json) is { } note)
                return note with { Missing = note.Missing ?? [] };
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (Exception)
        {
            // See below.
        }

        // It was written because something is missing, and a full disk may have cut it off.
        return new RecordingNote { Missing = [new MissingStretch(0, null, null)] };
    }

    /// <summary>With nothing to say, the file goes. Throws when the disk does.</summary>
    public void Save(string markdownPath)
    {
        var path = PathFor(markdownPath);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (IsEmpty)
                    File.Delete(path);
                else
                    Replace(path, JsonSerializer.Serialize(this, Json));
                return;
            }
            catch (Exception ex) when (attempt < 5 && ex is IOException or UnauthorizedAccessException)
            {
                // A virus scanner or a sync client, for a moment.
                Thread.Sleep(20);
            }
        }
    }

    /// <summary>In one go, so that whoever reads it at this moment gets the old one or the new one and not half of it.</summary>
    private static void Replace(string path, string text)
    {
        var next = path + ".tmp";
        try
        {
            File.WriteAllText(next, text);
            File.Move(next, path, overwrite: true);
        }
        catch (Exception)
        {
            File.Delete(next);
            throw;
        }
    }
}
