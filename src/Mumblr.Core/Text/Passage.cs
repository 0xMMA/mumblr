namespace Mumblr.Core.Text;

/// <summary>
/// The place in a text where the words of one recording went, or should have gone. Kept as the text in front of
/// it and not as a number: whatever was changed since, it is either still the same place or it is not.
/// </summary>
public sealed class Passage(string before)
{
    private string before = before;

    /// <summary>What did arrive there.</summary>
    public string Written { get; set; } = string.Empty;

    /// <summary>
    /// The text with these words in the place of what had arrived, or at its end when that has been changed
    /// since. Twice is better than not at all.
    /// </summary>
    /// <param name="gap">What goes between the words and a neighbour that leaves no space.</param>
    /// <param name="earlier">
    /// The others that wait for their words, said before these. Each remembers the text as it was, and this changes
    /// it for whatever stands behind.
    /// </param>
    /// <param name="later">And the ones said after them. In the same place they come behind.</param>
    public string Put(string text, string words, string gap, IEnumerable<Passage>? earlier = null, IEnumerable<Passage>? later = null)
    {
        var found = Find(text);
        var start = found ?? text.Length;
        var end = found is null ? start : start + Written.Length;

        var head = text[..start];
        var tail = text[end..];
        var put = head + (head.Length > 0 && !char.IsWhiteSpace(head[^1]) ? gap : string.Empty)
            + words
            + (tail.Length > 0 && !char.IsWhiteSpace(tail[0]) ? gap : string.Empty) + tail;

        foreach (var other in earlier ?? [])
            if (other.Find(text) is { } at && at >= end && at > start)
                other.MoveTo(put, at + put.Length - text.Length);
        foreach (var other in later ?? [])
            if (other.Find(text) is { } at && at >= end)
                other.MoveTo(put, at + put.Length - text.Length);
        return put;
    }

    private void MoveTo(string text, int position) => before = text[..position];

    /// <summary>Whether its place is still there. If not, the words go to the end.</summary>
    public bool IsIn(string text) => Find(text) is not null;

    private int? Find(string text)
    {
        if (text.StartsWith(before + Written, StringComparison.Ordinal))
            return before.Length;

        // Something was changed in front of it. A word or two could stand anywhere.
        var at = text.IndexOf(Written, StringComparison.Ordinal);
        return at >= 0 && Written.Split(default(char[]), StringSplitOptions.RemoveEmptyEntries).Length >= 3
            && text.IndexOf(Written, at + 1, StringComparison.Ordinal) < 0
                ? at
                : null;
    }
}
