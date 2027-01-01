using Mumblr.Core.Text;

namespace Mumblr.Core.Documents;

/// <summary>
/// The markdown file for one mumblr run plus the WAV and the raw transcript that sit next to it.
/// Created the moment the app spawns so a Claude Code session can already reference the path.
/// </summary>
public sealed class DictationDocument
{
    private bool takePending;

    /// <summary>What was said on the pages before this one, for an undo of the clear that ended them.</summary>
    private readonly Stack<string> clearedPages = new();

    private DictationDocument(string markdownPath, string wavPath)
    {
        MarkdownPath = markdownPath;
        WavPath = wavPath;
        RawPath = Path.ChangeExtension(markdownPath, ".raw.md");
    }

    public string MarkdownPath { get; }

    public string WavPath { get; }

    /// <summary>
    /// What speech-to-text produced (after the dictionary pass), and only that. Commands rewrite
    /// the markdown in place and revert is one step at a time; this file is the words as spoken,
    /// whatever ran over them. Nothing an LLM wrote ever lands here - and the file is read-only
    /// on disk between appends, because Claude has Edit rights in this folder and a prompt is
    /// not a guarantee.
    /// </summary>
    public string RawPath { get; }

    /// <summary>What was said since the page was last cleared. The file keeps the rest as well.</summary>
    public string RawText { get; private set; } = string.Empty;

    /// <summary>
    /// The markdown file as this window last wrote or read it. Anything else in there was put there by
    /// somebody else.
    /// </summary>
    public string Known { get; private set; } = string.Empty;

    /// <summary>
    /// What a write that failed was trying to leave. A full disk ends one half way through, and the
    /// beginning of our own text is not somebody else's change.
    /// </summary>
    private string? brokenWrite;

    public string Directory => Path.GetDirectoryName(MarkdownPath)!;

    /// <summary>Creates <c>dictated-&lt;timestamp&gt;.md</c> in <paramref name="targetDirectory"/> right away.</summary>
    public static DictationDocument Create(string targetDirectory, DateTimeOffset? now = null)
    {
        var full = Path.GetFullPath(targetDirectory);
        System.IO.Directory.CreateDirectory(full);

        var stamp = (now ?? DateTimeOffset.Now).ToString("yyyyMMdd-HHmmss");
        var markdown = Path.Combine(full, $"dictated-{stamp}.md");
        var wav = Path.Combine(full, $"dictated-{stamp}.wav");

        // Collisions only happen when two instances start in the same second.
        var suffix = 1;
        while (File.Exists(markdown))
        {
            markdown = Path.Combine(full, $"dictated-{stamp}-{suffix}.md");
            wav = Path.Combine(full, $"dictated-{stamp}-{suffix}.wav");
            suffix++;
        }

        File.WriteAllText(markdown, string.Empty);
        return new DictationDocument(markdown, wav);
    }

    /// <summary>
    /// The next segment opens a new paragraph: a recording the user started, as opposed to channel
    /// 1 resuming after a command, which continues the take.
    /// </summary>
    public void BeginTake() => takePending = true;

    /// <summary>
    /// Appends one committed segment. The file appears on first use. Throws when the disk does;
    /// the in-memory mirror changes only after the write, so the two never disagree.
    /// </summary>
    public void AppendRaw(string text)
    {
        if (text.Length == 0)
            return;

        var separator = takePending ? "\n\n"
            : RawText.Length > 0 && !char.IsWhiteSpace(RawText[^1]) ? " "
            : string.Empty;

        // A page can be empty while the file is not.
        var first = RawText.Length == 0 && clearedPages.All(page => page.Length == 0);

        SetReadOnly(false);
        File.AppendAllText(RawPath, first ? text : separator + text);

        takePending = false;
        RawText += RawText.Length == 0 ? text : separator + text;

        // After the mirror, and best effort: the chunk is already on disk, and failing to put the
        // attribute back is not worth losing a segment over.
        SetReadOnly(true);
    }

    /// <summary>
    /// A recording transcribed after the fact. The file only ever grows, so there it follows what had arrived of
    /// it; the page's own original has it once, in its place.
    /// </summary>
    public void AmendRaw(Passage place, string words, IEnumerable<Passage> earlier, IEnumerable<Passage> later)
    {
        var amended = place.Put(RawText, words, "\n\n", earlier, later);
        takePending = true;
        AppendRaw(words);
        RawText = amended;
    }

    private void SetReadOnly(bool readOnly)
    {
        try
        {
            if (File.Exists(RawPath))
                File.SetAttributes(RawPath, readOnly ? FileAttributes.ReadOnly : FileAttributes.Normal);
        }
        catch (Exception)
        {
            // The attribute is a guard rail, not the feature. A file system that will not carry it
            // still gets the text.
        }
    }

    /// <summary>The page was cleared: what is said from here on is a new original.</summary>
    public void BeginPage()
    {
        clearedPages.Push(RawText);
        RawText = string.Empty;
        takePending = true;
    }

    /// <summary>The clear was undone, so what was said before it and since belong together again.</summary>
    public void RejoinPage()
    {
        if (!clearedPages.TryPop(out var before))
            return;

        RawText = before.Length == 0 || RawText.Length == 0 ? before + RawText : $"{before}\n\n{RawText}";
    }

    /// <summary>Writes the in-memory buffer to disk. Called on every state change and on copy.</summary>
    public void Flush(string text)
    {
        try
        {
            File.WriteAllText(MarkdownPath, text);
        }
        catch (Exception)
        {
            brokenWrite = IsAsKnown() ? null : text;
            throw;
        }

        brokenWrite = null;
        Known = text;
    }

    /// <summary>A write that was refused has left nothing. False as well when nobody can tell.</summary>
    private bool IsAsKnown()
    {
        try
        {
            return File.ReadAllText(MarkdownPath) == Known;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Reads the file back into the buffer after <c>claude -p</c> edited it.</summary>
    public string Read() => Known = File.Exists(MarkdownPath) ? File.ReadAllText(MarkdownPath) : string.Empty;

    /// <summary>
    /// What another program made of the file, or null when it is as this window left it. A file that is
    /// gone is no change: the next write brings it back.
    /// </summary>
    public string? ReadOutsideChange()
    {
        if (!File.Exists(MarkdownPath))
            return null;

        var text = File.ReadAllText(MarkdownPath);

        // U+FFFD is a character that was cut in two.
        return text == Known || brokenWrite?.StartsWith(text.TrimEnd('\uFFFD'), StringComparison.Ordinal) == true ? null : text;
    }

    /// <summary>That change has been dealt with; the next one is measured against it.</summary>
    public void Accept(string outsideChange) => Known = outsideChange;
}
