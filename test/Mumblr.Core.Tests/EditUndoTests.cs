using Mumblr.Core.Text;

namespace Mumblr.Core.Tests;

public class EditUndoTests
{
    [Theory]
    // Nothing happened since.
    [InlineData("ähm der Gedanke", "Der Gedanke.", "Der Gedanke.", "ähm der Gedanke")]
    // Something behind the edit, in front of it, and both in a text with parts it did not touch.
    [InlineData("ähm eins", "Eins.", "Eins. Und zwei.", "ähm eins Und zwei.")]
    [InlineData("Anfang. ähm Ende", "Anfang. Ende", "Ganz am Anfang. Ende", "Ganz am Anfang. ähm Ende")]
    [InlineData("A ähm B C D", "A B C D", "A B C neu D", "A ähm B C neu D")]
    // Taken out rather than put in.
    [InlineData("A ähm B C D", "A B C D", "A B D", "A ähm B D")]
    // An edit that only deleted, with something said after it.
    [InlineData("Eins. Zwei.", "Eins.", "Eins. Drei.", "Eins. Zwei. Drei.")]
    // The edit itself, taken back by hand.
    [InlineData("", "Neu.", "Neu. Mehr.", " Mehr.")]
    public void What_came_later_stays_where_it_is(string before, string after, string now, string expected) =>
        EditUndo.Apply(before, after, now).ShouldBe(expected);

    [Theory]
    [InlineData("Eins.| Zwei.", "Eins. Zwei. Drei.", "Eins.| Zwei. Drei.")]
    [InlineData("Eins.| Zwei.", "Null. Eins. Zwei.", "Null. Eins.| Zwei.")]
    [InlineData("Eins. Zwei.|", "Eins. Zwei. Drei.", "Eins. Zwei. Drei.|")]
    [InlineData("Eins. Zw|ei. Drei.", "Eins. Neu. Drei.", "Eins. Neu|. Drei.")]
    [InlineData("|", "Neu.", "Neu.|")]
    public void A_place_in_the_text_moves_with_it(string before, string after, string expected)
    {
        var position = EditUndo.Follow(before.IndexOf('|'), before.Replace("|", ""), after);

        after.Insert(position, "|").ShouldBe(expected);
    }

    [Theory]
    [InlineData("alt", "ganz neuer Text", "ganz wirklich neuer Text")]
    [InlineData("alt", "neu", "")]
    public void A_change_inside_the_edit_cannot_be_told_from_it(string before, string after, string now) =>
        EditUndo.Apply(before, after, now).ShouldBeNull();
}
