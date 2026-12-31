using System.Text.RegularExpressions;

namespace Mumblr.Core.Text;

/// <summary>
/// Deterministic client side micro-postprocessing. No LLM: a plain dictionary of replacements
/// applied to committed transcript text ("clod code" -> "Claude Code").
///
/// Whole words only, with the two things German does to a name without making another word of it: an s at the
/// end, and hyphens to what it is joined with. A compound written as one word is left alone. A short entry would
/// turn up in the middle of words that have nothing to do with it.
/// </summary>
public sealed partial class TextPostProcessor
{
    private readonly List<(Regex Pattern, string Replacement)> rules;

    public TextPostProcessor(IReadOnlyDictionary<string, string> dictionary)
    {
        var entries = dictionary
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
            .Select(kv => (Term: kv.Key.Trim(), Replacement: kv.Value))
            // Longest first so "claude code" wins over a "code" rule.
            .OrderByDescending(entry => entry.Term.Length)
            .ToList();
        var terms = entries.Select(entry => entry.Term).ToHashSet(StringComparer.OrdinalIgnoreCase);

        rules = entries
            .Select(entry => (BuildPattern(entry.Term, TakesAnS(entry.Term, entry.Replacement) && !terms.Contains(entry.Term + "s")), entry.Replacement))
            .ToList();
    }

    public string Apply(string text)
    {
        if (string.IsNullOrEmpty(text) || rules.Count == 0)
            return text;

        foreach (var (pattern, replacement) in rules)
        {
            var before = text;
            text = pattern.Replace(before, match =>
                (IsJoined(before, match) ? SpaceInside().Replace(replacement, "-") : replacement)
                + (match.Groups["s"].Length > 0 ? "s" : string.Empty));
        }

        return text;
    }

    private static Regex BuildPattern(string term, bool takesAnS)
    {
        // \b does not fire next to non-word characters, so only add boundaries where they help.
        var escaped = Regex.Escape(term).Replace(@"\ ", "[ -]");
        var prefix = char.IsLetterOrDigit(term[0]) ? @"\b" : string.Empty;
        var suffix = char.IsLetterOrDigit(term[^1]) ? @"\b" : string.Empty;
        return new Regex(prefix + escaped + (takesAnS ? "(?<s>s?)" : string.Empty) + suffix, RegexOptions.IgnoreCase | RegexOptions.Compiled);
    }

    /// <summary>
    /// "Bridork" has a "Bridorks". A word that is only taken out has none, or its s would be left standing, and
    /// neither has one that ends in that sound already.
    /// </summary>
    private static bool TakesAnS(string term, string replacement) => EndsOpen(term) && EndsOpen(replacement);

    private static bool EndsOpen(string word) =>
        word.Length > 0 && char.IsLetter(word[^1]) && char.ToLowerInvariant(word[^1]) is not ('s' or '\u00DF' or 'x' or 'z');

    /// <summary>"Cloud-Code-Fenster" is one word and stays one. "Cloud-Code" alone is only the way it was heard.</summary>
    private static bool IsJoined(string text, Match match)
    {
        var end = match.Index + match.Length;
        return match.Value.Contains('-')
               && ((end + 1 < text.Length && text[end] == '-' && char.IsLetterOrDigit(text[end + 1]))
                   || (match.Index > 1 && text[match.Index - 1] == '-' && char.IsLetterOrDigit(text[match.Index - 2])));
    }

    [GeneratedRegex(@"(?<=[\p{L}\p{N}]) (?=[\p{L}\p{N}])")]
    private static partial Regex SpaceInside();
}
