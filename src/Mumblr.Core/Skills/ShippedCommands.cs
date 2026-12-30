namespace Mumblr.Core.Skills;

/// <summary>
/// The two commands that are there without a single skill installed. Text, not files: a skill of
/// the same name replaces them, which is all the editing they need.
/// </summary>
public static class ShippedCommands
{
    /// <summary>
    /// An instruction is English whoever reads it, and an English instruction over German dictation
    /// is exactly how a "fix the grammar" turns into a translation - so the text says out loud what
    /// the header prompt already demands.
    /// </summary>
    public static SlashCommand Grammar { get; } = new(
        "grammar",
        "Fix grammar and word order, change nothing else",
        Text: "Fix grammar, sentence structure and word order. Change nothing about the content. " +
              "Keep the language as it is: the text stays in the language it was dictated in, " +
              "and a technical term stays in the language it was said in.");

    /// <summary>
    /// The cautious flavour, on purpose. The dictation is a few minutes of thinking out loud about
    /// a codebase the model shaping it cannot see; a shaping that fills the gaps invents
    /// requirements. So: shape, and turn what is unclear into questions.
    /// </summary>
    public static SlashCommand Prompt { get; } = new(
        "prompt",
        "Shape it into a prompt for a coding agent, gaps as questions",
        Text: "Turn this dictation into a prompt for an AI coding agent. This is shaping, not " +
              "rewriting: keep the author's words, language and intent, and add nothing the author " +
              "did not say - no facts, no requirements, no steps. Remove speech artefacts and " +
              "repetition; one idea per sentence; technical terms exactly as said. Order it as: what " +
              "is wanted, the context given, the constraints. End with a section titled " +
              "'Open questions' that lists every gap and every contradiction as a question the " +
              "receiving agent has to ask before acting - answer none of them, resolve none of them " +
              "silently. Plain markdown sections, no XML tags.");

    public static IReadOnlyList<SlashCommand> All { get; } = [Grammar, Prompt];
}
