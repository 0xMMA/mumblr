using System.Text.RegularExpressions;

namespace Mumblr.Core.Text;

/// <summary>
/// Deterministic client side micro-postprocessing. No LLM: a plain dictionary of replacements
/// applied to committed transcript text ("clod code" -> "Claude Code").
///
/// Whole words only, with the two things German does to a name without making another word of it: an s at the
/// end ("Bridogs"), and hyphens to what it is joined with ("Cloud-Code-Fenster"). Those two have to be sure not to
/// touch what was right: a flag, a file name, a word that only looks like a name with an s. So they count only
/// with a capital, the way a name is written down, and the hyphens stay as they were heard.
///
/// A compound in one word is left alone. A short entry would turn up in the middle of words that have nothing to
/// do with it.
/// </summary>
public sealed class TextPostProcessor
{
    /// <summary>With an s, a shorter one is too often a word of its own: Klau and Klaus, bi and bis.</summary>
    private const int ShortestWithAnS = 5;

    /// <summary>The same for a name that was heard as several words: "Hör das" is not a form of "hör da".</summary>
    private const int ShortestLastWordWithAnS = 4;

    private readonly List<(Regex Pattern, string Replacement)> rules;

    /// <summary>What has an entry of its own, or is what another entry makes. Neither is a form of something else.</summary>
    private readonly HashSet<string> known;

    public TextPostProcessor(IReadOnlyDictionary<string, string> dictionary)
    {
        var entries = dictionary
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
            .Select(kv => (Term: kv.Key.Trim(), Replacement: kv.Value))
            // Longest first so "claude code" wins over a "code" rule.
            .OrderByDescending(entry => entry.Term.Length)
            .ToList();

        rules = entries.Select(entry => (BuildPattern(entry.Term, entry.Replacement), entry.Replacement)).ToList();
        known = entries
            .SelectMany(entry => entry.Replacement.Split(' ', '-').Append(entry.Replacement).Append(entry.Term))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public string Apply(string text)
    {
        if (string.IsNullOrEmpty(text) || rules.Count == 0)
            return text;

        foreach (var (pattern, replacement) in rules)
            text = pattern.Replace(text, match => Replace(match, replacement));

        return text;
    }

    private string Replace(Match match, string replacement)
    {
        var s = match.Groups["s"].Length > 0 ? "s" : string.Empty;
        var hyphens = match.Groups["between"].Captures.Count(between => between.Value == "-");
        if (s.Length == 0 && hyphens == 0)
            return replacement;

        if (!char.IsUpper(match.Value[0]) || known.Contains(match.Value))
            return match.Value;

        if (hyphens == 0)
            return replacement + s;

        return hyphens == match.Groups["between"].Captures.Count && CanBeJoined(replacement)
            ? replacement.Replace(' ', '-') + s
            : match.Value;
    }

    private static Regex BuildPattern(string term, string replacement)
    {
        // \b does not fire next to non-word characters, so only add boundaries where they help.
        var escaped = Regex.Escape(term).Replace(@"\ ", "(?<between>[ -])");
        var prefix = char.IsLetterOrDigit(term[0]) ? @"\b" : string.Empty;
        var suffix = char.IsLetterOrDigit(term[^1]) ? @"\b" : string.Empty;
        var s = TakesAnS(term, replacement) ? "(?<s>s?)" : string.Empty;
        return new Regex(prefix + escaped + s + suffix, RegexOptions.IgnoreCase | RegexOptions.Compiled);
    }

    /// <summary>
    /// "Bridork" has a "Bridorks". A word that is only taken out has none, or its s would be left standing, and
    /// neither has one that ends in that sound already, or a Branch, which has Branches.
    /// </summary>
    private static bool TakesAnS(string term, string replacement) =>
        term.Length >= ShortestWithAnS && term.Length - term.LastIndexOf(' ') > ShortestLastWordWithAnS
        && EndsOpen(term) && EndsOpen(replacement)
        && !replacement.EndsWith("ch", StringComparison.OrdinalIgnoreCase) && !replacement.EndsWith("sh", StringComparison.OrdinalIgnoreCase);

    private static bool EndsOpen(string word) =>
        word.Length > 0 && char.IsLetter(word[^1]) && char.ToLowerInvariant(word[^1]) is not ('s' or '\u00DF' or 'x' or 'z');

    /// <summary>Not a line break, and not nothing: either would leave half a word behind.</summary>
    private static bool CanBeJoined(string replacement) =>
        replacement.Length > 0 && replacement[0] is not (' ' or '-') && replacement[^1] != ' ' && !replacement.Contains('\n');
}
