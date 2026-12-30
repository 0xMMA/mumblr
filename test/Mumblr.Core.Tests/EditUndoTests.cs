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
    // Before it and behind it at once.
    [InlineData("Das Haus steht.", "Das Maus steht.", "Titel. Das Maus steht. Und mehr.", "Titel. Das Haus steht. Und mehr.")]
    [InlineData("Der kurze Satz.", "Der sehr viel längere Satz.", "Titel. Der sehr viel längere Satz. Ende.", "Titel. Der kurze Satz. Ende.")]
    // The full stop both texts end with is no sign that nothing came behind.
    [InlineData("We use Postgres and maybe Redis.", "We use Postgres.", "# Plan\n\nWe use Postgres. Then the tests.", "# Plan\n\nWe use Postgres and maybe Redis. Then the tests.")]
    [InlineData("We use Postgres and maybe Redis.", "We use Postgres.", "I use Postgres. Then the tests.", "I use Postgres and maybe Redis. Then the tests.")]
    [InlineData("Eins. Zwei.", "Eins.", "Titel. Eins. Drei.", "Titel. Eins. Zwei. Drei.")]
    [InlineData("ähm der Satz.", "Der Satz.", "Dann das. Der Satz. Mehr.", "Dann das. ähm der Satz. Mehr.")]
    // Its word is there twice, and the words around it say which one.
    [InlineData("Das Haus steht.", "Das Maus steht.", "Eine Maus. Das Maus steht. Ende.", "Eine Maus. Das Haus steht. Ende.")]
    [InlineData("Hier: Das Haus steht.", "Hier: Das Maus steht.", "Eine Maus. Das Maus steht. Ende.", "Eine Maus. Das Haus steht. Ende.")]
    // One letter behind a sentence that was taken out.
    [InlineData("Eins. Zwei.", "Eins.", "Eins!", "Eins! Zwei.")]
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
    // Its word is there twice in the same company, or only as a part of another one.
    [InlineData("Hier: Das Haus steht.", "Hier: Das Maus steht.", "Das Maus steht. Das Maus steht. Ende.")]
    [InlineData("Das Haus steht.", "Das Maus steht.", "Titel. Das Mausoleum steht. Ende.")]
    // Written anew by hand. That the word next to the gap is in there too makes it no place for the rest.
    [InlineData("Kauf Milch und Brot ein.", "Kauf Brot ein.", "Bitte lies das Brot vor.")]
    public void A_change_inside_the_edit_cannot_be_told_from_it(string before, string after, string now) =>
        EditUndo.Apply(before, after, now).ShouldBeNull();
}
