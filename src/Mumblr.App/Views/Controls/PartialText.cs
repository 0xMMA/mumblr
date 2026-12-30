using System;
using System.Collections.Generic;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit.Rendering;

namespace Mumblr.App.Views.Controls;

/// <summary>
/// The words speech-to-text has not committed to yet, drawn in the text where they will land. They
/// wrap and push the page along like real ones, and the document knows nothing about them.
///
/// A line transformer rather than an element generator: AvaloniaEdit stops running generators on
/// lines over 3000 characters, and a dictation is one line per take.
/// </summary>
internal sealed class PartialText : IVisualLineTransformer
{
    public int Offset { get; private set; }

    public string Text { get; private set; } = string.Empty;

    public IBrush? Foreground { get; init; }

    public void Set(int offset, string text) => (Offset, Text) = (offset, text);

    public void Transform(ITextRunConstructionContext context, IList<VisualLineElement> elements)
    {
        var line = context.VisualLine;
        var relative = Offset - line.FirstDocumentLine.Offset;
        if (Text.Length == 0 || relative < 0 || Offset > line.LastDocumentLine.EndOffset)
            return;

        var properties = new VisualLineElementTextRunProperties(context.GlobalTextRunProperties);
        if (Foreground is not null)
            properties.SetForegroundBrush(Foreground);

        // Replacing nothing is how a transformer inserts: it recalculates the offsets, which adding
        // to the list directly would not.
        line.ReplaceElement(IndexAt(elements, relative), 0, new Element(Text, properties));
    }

    /// <summary>The element that starts at this offset, after splitting the one that runs across it.</summary>
    private static int IndexAt(IList<VisualLineElement> elements, int offset)
    {
        for (var i = 0; i < elements.Count; i++)
        {
            var into = offset - elements[i].RelativeTextOffset;
            if (into <= 0)
                return i;

            if (into < elements[i].DocumentLength && elements[i].CanSplit)
            {
                elements[i].Split(elements[i].VisualColumn + into, elements, i);
                return i + 1;
            }
        }

        // Behind everything, which is where a dictation nearly always is.
        return elements.Count;
    }

    private sealed class Element(string text, TextRunProperties properties) : VisualLineElement(text.Length, 0)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) =>
            new TextCharacters(text.AsMemory(startVisualColumn - VisualColumn), properties);

        public override ReadOnlyMemory<char> GetPrecedingText(int visualColumnLimit, ITextRunConstructionContext context) =>
            text.AsMemory(0, visualColumnLimit - VisualColumn);

        public override bool IsWhitespace(int visualColumn) => char.IsWhiteSpace(text[visualColumn - VisualColumn]);
    }
}
