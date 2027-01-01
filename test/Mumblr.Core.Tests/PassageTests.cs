using Mumblr.Core.Text;

namespace Mumblr.Core.Tests;

public class PassageTests
{
    [Theory]
    [InlineData("", "", "", "Neu.")]
    [InlineData("Davor.", "", "Davor.", "Davor. Neu.")]
    [InlineData("Davor.", " Halb", "Davor. Halb", "Davor. Neu.")]
    [InlineData("Davor.", " Halb", "Davor. Halb und danach.", "Davor. Neu. und danach.")]
    [InlineData("", "Halb", "Halb", "Neu.")]
    [InlineData("", "", "Danach.", "Neu. Danach.")]
    [InlineData("Zeile\n", "Halb", "Zeile\nHalb\nDanach", "Zeile\nNeu.\nDanach")]
    public void The_words_go_where_they_belong(string before, string arrived, string now, string expected) =>
        new Passage(before) { Written = arrived }.Put(now, "Neu.", " ").ShouldBe(expected);

    [Theory]
    [InlineData("Davor.", " Halb", "Anders. Halb", "Anders. Halb Neu.")]
    [InlineData("Davor.", " Halb", "Davor. Ganz", "Davor. Ganz Neu.")]
    [InlineData("Davor.", " Halb", "", "Neu.")]
    public void And_to_the_end_when_that_place_is_gone(string before, string arrived, string now, string expected) =>
        new Passage(before) { Written = arrived }.Put(now, "Neu.", " ").ShouldBe(expected);

    [Theory]
    [InlineData("Anders. Der halbe Satz hier", "Anders. Neu.")]
    [InlineData("Anders. Der halbe Satz hier. Der halbe Satz hier", "Anders. Der halbe Satz hier. Der halbe Satz hier Neu.")]
    public void What_had_arrived_is_found_again_where_there_is_one_of_it(string now, string expected) =>
        new Passage("Davor. ") { Written = "Der halbe Satz hier" }.Put(now, "Neu.", " ").ShouldBe(expected);

    [Fact]
    public void The_ones_behind_it_move_along()
    {
        // Two takes that arrived in part, and one of which nothing did.
        var first = new Passage(string.Empty) { Written = "Eins" };
        var second = new Passage("Eins") { Written = " Zwei" };
        var third = new Passage("Eins Zwei");

        var text = first.Put("Eins Zwei", "Eins und mehr.", " ", later: [second, third]);
        text = third.Put(text, "Drei.", " ", earlier: [second]);
        second.Put(text, "Zwei und mehr.", " ").ShouldBe("Eins und mehr. Zwei und mehr. Drei.");
    }

    [Fact]
    public void In_the_same_place_the_order_is_the_one_they_were_said_in()
    {
        var first = new Passage("Davor.");
        var second = new Passage("Davor.");

        var text = second.Put("Davor.", "Zwei.", " ", earlier: [first]);
        first.Put(text, "Eins.", " ", later: [second]).ShouldBe("Davor. Eins. Zwei.");
    }
}
