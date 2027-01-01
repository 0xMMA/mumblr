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
}
