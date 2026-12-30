using System.Text;

namespace Mumblr.Core.Herdr;

/// <summary>
/// Turns a text into what a terminal sends for a paste. herdr writes the bytes as they are, so whatever
/// would be a key on the other side has to be gone by then.
/// </summary>
public static class HerdrPaste
{
    public const string Start = "\e[200~";
    public const string End = "\e[201~";

    /// <param name="keepLines">
    /// Only where an agent takes the text. A shell runs a line when it ends, and one that does not know
    /// pastes - PowerShell - would run every line of a dictation.
    /// </param>
    public static string Wrap(string text, bool keepLines)
    {
        var clean = new StringBuilder(text.Length + Start.Length + End.Length).Append(Start);

        foreach (var c in text.ReplaceLineEndings("\n").TrimEnd('\n'))
        {
            if (c is '\n' or '\t')
                clean.Append(keepLines ? c : ' ');
            // Escape above all: it is what the end of the paste begins with.
            else if (!char.IsControl(c))
                clean.Append(c);
        }

        return clean.Append(End).ToString();
    }
}
