namespace Mumblr.Core.Text;

/// <summary>Takes an edit back out of a text that has moved on since.</summary>
public static class EditUndo
{
    /// <summary>
    /// The text without the edit and with what was changed after it, or null when the two cannot be
    /// told apart because the later change is inside what the edit wrote.
    /// </summary>
    /// <param name="before">What the edit started from.</param>
    /// <param name="after">What the edit left.</param>
    /// <param name="now">What is there now.</param>
    public static string? Apply(string before, string after, string now)
    {
        // Still there as a whole: whatever came later was put around it.
        if (!string.IsNullOrWhiteSpace(after) && Once(now, after) is { } whole)
            return string.Concat(now.AsSpan(0, whole), before, now.AsSpan(whole + after.Length));

        var edit = Span.Between(before, after);
        var later = Span.Between(after, now);

        // Both measured in "after", the one text the two changes have in common.
        if (later.Start >= edit.NewEnd && IsOneChange(after, now, later, after[..later.Start]))
        {
            var shift = before.Length - after.Length;
            return string.Concat(before.AsSpan(0, later.Start + shift), later.Text(now), before.AsSpan(later.OldEnd + shift));
        }

        return later.OldEnd <= edit.Start && IsOneChange(after, now, later, after[later.OldEnd..])
            ? string.Concat(before.AsSpan(0, later.Start), later.Text(now), before.AsSpan(later.OldEnd))
            : ApplyInPlace(before, after, now, edit);
    }

    /// <summary>
    /// Whether what is the same on the side of the edit is the same text, and not by chance. Something changed
    /// in front of the edit and a sentence added behind it look like one change as well when both texts end
    /// with a full stop, and the edit would be taken back at the end of the wrong sentence.
    /// </summary>
    private static bool IsOneChange(string after, string now, Span later, string shared) =>
        shared.Length == after.Length || HasSpace(shared)
        || (!HasSpace(after.AsSpan(later.Start, later.OldEnd - later.Start)) && !HasSpace(later.Text(now)));

    /// <summary>
    /// Something changed in front of the edit and something behind it. What the edit wrote is then still
    /// there, and is found by the words around it.
    /// </summary>
    private static string? ApplyInPlace(string before, string after, string now, Span edit)
    {
        // Whole words. "Haus" to "Maus" is one letter, and one letter is found in anything.
        var (start, oldEnd, newEnd) = edit;
        while (start > 0 && !char.IsWhiteSpace(after[start - 1]))
            start--;
        for (; newEnd < after.Length && !char.IsWhiteSpace(after[newEnd]); newEnd++)
            oldEnd++;

        // With a neighbour, because a word alone can stand in any sentence: an edit that only took something
        // out has left nothing but the word next to the gap. Three words are enough by themselves.
        var left = WordBefore(after, start);
        var right = WordBehind(after, newEnd);
        var alone = (left == start && right == newEnd) || WordsIn(after.AsSpan(start, newEnd - start)) >= 3;

        foreach (var (from, to) in new[] { (left, right), (left, newEnd), (start, right), (start, newEnd) })
        {
            if (from == start && to == newEnd && !alone)
                continue;

            var known = after[from..to];
            if (string.IsNullOrWhiteSpace(known) || Once(after, known) is null || Once(now, known) is not { } at)
                continue;

            return string.Concat(
                now.AsSpan(0, at + start - from),
                before.AsSpan(start, oldEnd - start),
                now.AsSpan(at + newEnd - from));
        }

        return null;
    }

    private static int WordBefore(string text, int position)
    {
        var at = position;
        while (at > 0 && char.IsWhiteSpace(text[at - 1]))
            at--;
        if (at == 0)
            return position;
        while (at > 0 && !char.IsWhiteSpace(text[at - 1]))
            at--;
        return at;
    }

    private static int WordBehind(string text, int position)
    {
        var at = position;
        while (at < text.Length && char.IsWhiteSpace(text[at]))
            at++;
        if (at == text.Length)
            return position;
        while (at < text.Length && !char.IsWhiteSpace(text[at]))
            at++;
        return at;
    }

    private static int WordsIn(ReadOnlySpan<char> text)
    {
        var count = 0;
        for (var i = 0; i < text.Length; i++)
            if (!char.IsWhiteSpace(text[i]) && (i == 0 || char.IsWhiteSpace(text[i - 1])))
                count++;
        return count;
    }

    private static bool HasSpace(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
            if (char.IsWhiteSpace(c))
                return true;
        return false;
    }

    /// <summary>Where it stands as words of its own, or null when that is nowhere or in several places.</summary>
    private static int? Once(string text, string words)
    {
        var at = text.IndexOf(words, StringComparison.Ordinal);
        if (at < 0 || text.IndexOf(words, at + 1, StringComparison.Ordinal) >= 0)
            return null;

        var end = at + words.Length;
        return (at == 0 || char.IsWhiteSpace(text[at - 1]) || char.IsWhiteSpace(words[0]))
            && (end == text.Length || char.IsWhiteSpace(text[end]) || char.IsWhiteSpace(words[^1])) ? at : null;
    }

    /// <summary>
    /// Where a place in the text is after the text was changed around it. The end stays the end, whatever
    /// was put there.
    /// </summary>
    public static int Follow(int position, string before, string after)
    {
        if (position >= before.Length)
            return after.Length;

        var change = Span.Between(before, after);
        return position <= change.Start ? position
            : position >= change.OldEnd ? position + after.Length - before.Length
            : change.NewEnd;
    }

    /// <summary>The one stretch that differs: from where, to where in the old text, to where in the new one.</summary>
    private readonly record struct Span(int Start, int OldEnd, int NewEnd)
    {
        public ReadOnlySpan<char> Text(string now) => now.AsSpan(Start, NewEnd - Start);

        public static Span Between(string old, string now)
        {
            var start = old.AsSpan().CommonPrefixLength(now);
            var most = Math.Min(old.Length, now.Length) - start;

            var end = 0;
            while (end < most && old[^(end + 1)] == now[^(end + 1)])
                end++;

            return new Span(start, old.Length - end, now.Length - end);
        }
    }
}
