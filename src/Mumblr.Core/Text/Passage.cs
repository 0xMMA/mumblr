namespace Mumblr.Core.Text;

/// <summary>
/// The place in a text where the words of one recording went, or should have gone. Kept as the text in front of
/// it and not as a number: whatever was changed since, it is either still the same place or it is not.
/// </summary>
public sealed class Passage(string before)
{
    /// <summary>What did arrive there.</summary>
    public string Written { get; set; } = string.Empty;

    /// <summary>
    /// The text with these words in the place of what had arrived, or at its end when that has been changed
    /// since. Twice is better than not at all.
    /// </summary>
    /// <param name="gap">What goes between the words and a neighbour that leaves no space.</param>
    public string Put(string text, string words, string gap)
    {
        var (start, end) = text.StartsWith(before + Written, StringComparison.Ordinal)
            ? (before.Length, before.Length + Written.Length)
            : (text.Length, text.Length);

        var head = text[..start];
        var tail = text[end..];
        return head + (head.Length > 0 && !char.IsWhiteSpace(head[^1]) ? gap : string.Empty)
            + words
            + (tail.Length > 0 && !char.IsWhiteSpace(tail[0]) ? gap : string.Empty) + tail;
    }
}
