using System.Text;

namespace Mumblr.Core.Skills;

/// <summary>
/// A SKILL.md or a command file: YAML frontmatter, then the instructions. This reads the few keys
/// the menu needs and no more - a YAML parser for a name and a description would be the larger
/// risk, and anything it does not understand is simply not shown.
/// </summary>
/// <param name="Keys">Top-level scalar keys, lower case. A folded or continued value is one line.</param>
/// <param name="Body">Everything below the frontmatter.</param>
public sealed record SkillFile(IReadOnlyDictionary<string, string> Keys, string Body)
{
    public string? Get(string key) => Keys.TryGetValue(key, out var value) && value.Length > 0 ? value : null;

    /// <summary>
    /// Strict UTF-8: this text is an instruction that gets carried out over somebody's words, and
    /// one with replacement characters in it should fail rather than run in half.
    /// </summary>
    public static SkillFile Read(string path) => Parse(
        File.ReadAllText(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)));

    public static SkillFile Parse(string content)
    {
        var lines = content.TrimStart('\uFEFF').Replace("\r\n", "\n").Split('\n');
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var end = lines[0].TrimEnd() == "---" ? Array.FindIndex(lines, 1, line => line.TrimEnd() == "---") : -1;
        if (end < 0)
            return new SkillFile(keys, content.Trim());

        string? current = null;
        foreach (var line in lines[1..end])
        {
            // An indented line continues the value above it: a folded block, or a plain scalar
            // that wrapped. List items land here too and only ever make a value nobody reads longer.
            if (line.Length > 0 && char.IsWhiteSpace(line[0]))
            {
                if (current is not null)
                    keys[current] = (keys[current] + " " + line.Trim()).Trim();
                continue;
            }

            var separator = line.IndexOf(':');
            if (separator <= 0 || line[0] == '#')
            {
                current = null;
                continue;
            }

            current = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();

            if (value.Length > 0 && value[0] is not ('"' or '\'') && value.IndexOf(" #", StringComparison.Ordinal) is > 0 and var comment)
                value = value[..comment].TrimEnd();

            // ">" and "|", with or without a chomping mark, announce a block; they are not its text.
            keys[current] = value is ">" or "|" or ">-" or "|-" or ">+" or "|+" ? string.Empty : value;
        }

        foreach (var key in keys.Keys.ToList())
            keys[key] = Unquote(keys[key]);

        return new SkillFile(keys, string.Join('\n', lines[(end + 1)..]).Trim());
    }

    private static string Unquote(string value)
    {
        if (value.Length < 2 || value[0] != value[^1])
            return value;

        return value[0] switch
        {
            '"' => value[1..^1].Replace("\\\"", "\"").Replace("\\n", " "),
            '\'' => value[1..^1].Replace("''", "'"),
            _ => value,
        };
    }
}
