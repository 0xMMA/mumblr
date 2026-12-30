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
        var edit = Span.Between(before, after);
        var later = Span.Between(after, now);

        // Both measured in "after", the one text the two changes have in common.
        if (later.Start >= edit.NewEnd)
        {
            var shift = before.Length - after.Length;
            return string.Concat(before.AsSpan(0, later.Start + shift), later.Text(now), before.AsSpan(later.OldEnd + shift));
        }

        return later.OldEnd <= edit.Start
            ? string.Concat(before.AsSpan(0, later.Start), later.Text(now), before.AsSpan(later.OldEnd))
            : ApplyInPlace(before, after, now, edit);
    }

    /// <summary>
    /// Something changed in front of the edit and something behind it. What the edit wrote is then still
    /// there, and can be told from the rest as long as it is there once.
    /// </summary>
    private static string? ApplyInPlace(string before, string after, string now, Span edit)
    {
        // Whole words. "Haus" to "Maus" is one letter, and one letter is found in anything.
        var (start, oldEnd, newEnd) = edit;
        while (start > 0 && !char.IsWhiteSpace(after[start - 1]))
            start--;
        for (; newEnd < after.Length && !char.IsWhiteSpace(after[newEnd]); newEnd++)
            oldEnd++;

        var written = after[start..newEnd];
        if (string.IsNullOrWhiteSpace(written) || Once(after, written) is null || Once(now, written) is not { } at)
            return null;

        return string.Concat(now.AsSpan(0, at), before.AsSpan(start, oldEnd - start), now.AsSpan(at + written.Length));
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
