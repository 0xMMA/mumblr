namespace Mumblr.Core.Documents;

/// <summary>
/// The <c>.raw.md</c> of a dictation: what was said, and nothing an LLM wrote. It only grows, and it is
/// read-only on disk in between, because Claude has Edit rights in the folder and a prompt is not a guarantee.
/// </summary>
public static class RawFile
{
    /// <summary>Throws when the disk does.</summary>
    public static void Append(string path, string text)
    {
        SetReadOnly(path, false);
        File.AppendAllText(path, text);

        // Best effort: the text is on the disk already, and failing to put the attribute back is not worth
        // losing it over.
        SetReadOnly(path, true);
    }

    /// <summary>The text of a stretch that was fetched later, as a paragraph of its own.</summary>
    public static void AppendParagraph(string path, string text) =>
        Append(path, File.Exists(path) && new FileInfo(path).Length > 0 ? "\n\n" + text : text);

    private static void SetReadOnly(string path, bool readOnly)
    {
        try
        {
            if (File.Exists(path))
                File.SetAttributes(path, readOnly ? FileAttributes.ReadOnly : FileAttributes.Normal);
        }
        catch (Exception)
        {
            // The attribute is a guard rail, not the feature. A file system that will not carry it
            // still gets the text.
        }
    }
}
