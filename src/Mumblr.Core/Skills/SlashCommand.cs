namespace Mumblr.Core.Skills;

/// <summary>
/// One entry behind the "/" in the command field. Either a command mumblr ships, which carries its
/// text, or a skill of the user's own Claude Code, which is a file read when it is run - so an
/// edit to a skill reaches the next run without anything here having to watch for it.
/// </summary>
/// <param name="Name">What follows the slash: "grammar", "humanizer", "caveman:compress".</param>
/// <param name="Description">One line for the menu.</param>
/// <param name="Text">The instruction itself, for a shipped command.</param>
/// <param name="Path">The markdown file holding it, for a skill.</param>
public sealed record SlashCommand(string Name, string Description, string? Text = null, string? Path = null)
{
    public bool IsShipped => Text is not null;

    /// <summary>What the user types and what the history shows.</summary>
    public string Display => "/" + Name;

    /// <summary>
    /// The instruction for Claude, with whatever the user typed after the name. Throws when the
    /// skill file cannot be read; the caller has a place to say so.
    /// </summary>
    public string Compose(string arguments)
    {
        arguments = arguments.Trim();

        if (Text is not null)
            return arguments.Length == 0 ? Text : $"{Text}\n\nThe author adds: {arguments}";

        var body = SkillFile.Read(Path!).Body;

        // The placeholder Claude Code itself fills in. A skill that uses it says where the words
        // belong; one that does not gets them in front.
        var placed = body.Contains("$ARGUMENTS", StringComparison.Ordinal);
        if (placed)
            body = body.Replace("$ARGUMENTS", arguments, StringComparison.Ordinal);

        var added = placed || arguments.Length == 0 ? string.Empty : $"The author adds: {arguments}\n\n";

        // Read and handed over as text rather than invoked by name: claude runs with --safe-mode
        // here, which switches skills off together with the hooks and output styles that must not
        // touch a dictation. The framing carries what the skill's author could not know - that
        // there is one file, two tools and nobody to answer.
        return $"""
            Apply the skill below to the dictation file. The author picked it by name for this edit, so
            follow what it says about the text. It was not written for this place: where it wants other
            files changed, commands run, a question answered or a report written, leave that part out.

            {added}<skill name="{Name}" directory="{System.IO.Path.GetDirectoryName(Path)}">
            {body}
            </skill>
            """;
    }
}
