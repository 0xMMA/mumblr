using Mumblr.Core.Text;

namespace Mumblr.Core.Tests;

public class TextPostProcessorTests
{
    [Fact]
    public void Replaces_a_dictated_mishearing()
    {
        var processor = new TextPostProcessor(new Dictionary<string, string> { ["clod code"] = "Claude Code" });

        processor.Apply("dann macht clod code das").ShouldBe("dann macht Claude Code das");
    }

    [Fact]
    public void Matches_case_insensitively()
    {
        var processor = new TextPostProcessor(new Dictionary<string, string> { ["clod code"] = "Claude Code" });

        processor.Apply("Clod Code startet").ShouldBe("Claude Code startet");
    }

    [Fact]
    public void Does_not_replace_inside_a_longer_word()
    {
        var processor = new TextPostProcessor(new Dictionary<string, string> { ["net"] = ".NET" });

        processor.Apply("Internet").ShouldBe("Internet");
    }

    [Fact]
    public void Applies_the_longest_rule_first()
    {
        var processor = new TextPostProcessor(new Dictionary<string, string>
        {
            ["code"] = "Code",
            ["clod code"] = "Claude Code",
        });

        processor.Apply("clod code").ShouldBe("Claude Code");
    }

    [Fact]
    public void Leaves_text_untouched_without_rules()
    {
        var processor = new TextPostProcessor(new Dictionary<string, string>());

        processor.Apply("nichts zu tun").ShouldBe("nichts zu tun");
    }

    [Fact]
    public void Replacement_containing_a_dollar_sign_is_literal()
    {
        var processor = new TextPostProcessor(new Dictionary<string, string> { ["dollar"] = "$1" });

        processor.Apply("dollar").ShouldBe("$1");
    }

    private static readonly TextPostProcessor Names = new(new Dictionary<string, string>
    {
        ["bridog"] = "Bridork",
        ["hörder"] = "Herdr",
        ["cloud code"] = "Claude Code",
        ["dotnet"] = ".NET",
        ["cuber netes"] = "K8s",
        ["fuchs"] = "Fox",
        ["\u00E4hm"] = "",
        ["neue zeile"] = "\n",
        ["link"] = "Link",
        ["links"] = "links",
        ["front-end"] = "Frontend",
    });

    [Theory]
    [InlineData("Bridogs Fenster", "Bridorks Fenster")]
    [InlineData("BRIDOGS", "Bridorks")]
    [InlineData("bridog's", "Bridork's")]
    [InlineData("die Cloud Codes", "die Claude Codes")]
    public void A_name_keeps_its_s(string heard, string meant) => Names.Apply(heard).ShouldBe(meant);

    [Theory]
    [InlineData("cuber netess", "cuber netess")] // K8ss
    [InlineData("fuchss", "fuchss")]
    [InlineData("\u00E4hms", "\u00E4hms")] // would leave the s
    [InlineData("neue zeiles", "neue zeiles")]
    [InlineData("links davon ein link", "links davon ein Link")] // has an entry of its own
    public void Not_every_word_has_one(string heard, string meant) => Names.Apply(heard).ShouldBe(meant);

    [Theory]
    [InlineData("das Hörder-Fenster", "das Herdr-Fenster")]
    [InlineData("das Cloud-Code-Fenster", "das Claude-Code-Fenster")]
    [InlineData("mein Test-Cloud-Code", "mein Test-Claude-Code")]
    [InlineData("in Cloud-Code, dann", "in Claude Code, dann")]
    [InlineData("in Cloud-Code - dann", "in Claude Code - dann")]
    [InlineData("in Cloud Code dann", "in Claude Code dann")]
    [InlineData("front end", "front end")] // written with a hyphen, so that is what is meant
    public void A_hyphen_is_no_other_word(string heard, string meant) => Names.Apply(heard).ShouldBe(meant);

    [Theory]
    [InlineData("Hörderfenster")]
    [InlineData("Bridogsfenster")]
    [InlineData("Unbridog")]
    public void A_compound_in_one_word_is_left_alone(string heard) => Names.Apply(heard).ShouldBe(heard);
}
