using Mumblr.App.ViewModels;
using Mumblr.Core.Skills;

namespace Mumblr.App.Tests;

public class ComposerTests
{
    private readonly FakeSkills skills = new();
    private readonly List<string> ran = [];
    private readonly ComposerViewModel composer;

    public ComposerTests()
    {
        skills.Commands.Add(new SlashCommand("caveman:compress", "Compress memory files", Path: "x"));
        skills.Commands.Add(new SlashCommand("humanizer", "Remove signs of AI writing", Path: "x"));
        skills.Commands.Add(new SlashCommand("review-pr", "Review code", Path: "x"));

        composer = new ComposerViewModel(skills, (input, accepted) =>
        {
            ran.Add(input);
            accepted();
            return Task.CompletedTask;
        });
    }

    private IEnumerable<string> Matches => composer.Matches.Select(command => command.Name);

    [Fact]
    public void A_slash_offers_everything_and_highlights_the_first()
    {
        composer.Text = "/";

        composer.IsMenuOpen.ShouldBeTrue();
        Matches.ShouldBe(["grammar", "prompt", "caveman:compress", "humanizer", "review-pr"]);
        composer.Selected!.Name.ShouldBe("grammar");
    }

    [Theory]
    [InlineData("/h", "humanizer")]
    [InlineData("/PRO", "prompt")]
    [InlineData("/comp", "caveman:compress")] // a part of the name
    [InlineData("/pr", "prompt,review-pr,caveman:compress")] // its start, a part of it, somewhere in it
    [InlineData("/signs", "humanizer")]       // the description, once there is enough to go by
    [InlineData("/si", "")]
    public void Typing_narrows_it_down(string text, string expected)
    {
        composer.Text = text;

        string.Join(',', Matches).ShouldBe(expected);
        composer.HasNoMatches.ShouldBe(expected.Length == 0);
    }

    [Fact]
    public async Task A_name_typed_in_full_is_the_one_that_runs()
    {
        skills.Commands.Add(new SlashCommand("pr", "Open a pull request", Path: "x"));

        composer.Text = "/pr";
        await composer.SubmitCommand.ExecuteAsync(null);

        ran.ShouldBe(["/pr"]);
    }

    [Theory]
    [InlineData("mach das / kürzer")]
    [InlineData("/grammar und kürzer")]
    [InlineData("/grammar ")]
    [InlineData("")]
    public void The_menu_is_only_for_the_name(string text)
    {
        composer.Text = "/";
        composer.Text = text;

        composer.IsMenuOpen.ShouldBeFalse();
        composer.HasNoMatches.ShouldBeFalse();
    }

    [Fact]
    public void The_disk_is_read_once_per_opening()
    {
        composer.Text = "/";
        composer.Text = "/g";
        composer.Text = "/gr";
        skills.Reads.ShouldBe(1);

        composer.Text = "";
        skills.Commands.Add(new SlashCommand("new", "Written just now", Path: "x"));
        composer.Text = "/new";
        Matches.ShouldBe(["new"]);
    }

    [Fact]
    public void The_highlight_goes_round()
    {
        composer.Text = "/";

        composer.MoveSelection(-1);
        composer.Selected!.Name.ShouldBe("review-pr");

        composer.MoveSelection(1);
        composer.Selected!.Name.ShouldBe("grammar");
    }

    [Fact]
    public void Moving_in_an_empty_menu_does_nothing()
    {
        composer.Text = "/nothing-like-it";

        composer.MoveSelection(1);

        composer.Selected.ShouldBeNull();
    }

    [Fact]
    public async Task Enter_runs_the_highlighted_entry()
    {
        composer.Text = "/hum";
        await composer.SubmitCommand.ExecuteAsync(null);

        ran.ShouldBe(["/humanizer"]);
        composer.Text.ShouldBeEmpty();
        composer.IsMenuOpen.ShouldBeFalse();
    }

    [Fact]
    public async Task Enter_on_a_name_that_matches_nothing_passes_it_on_to_be_refused_by_name()
    {
        composer.Text = "/nothing-like-it";
        await composer.SubmitCommand.ExecuteAsync(null);

        ran.ShouldBe(["/nothing-like-it"]);
    }

    [Fact]
    public async Task Enter_on_nothing_runs_nothing()
    {
        composer.Text = "   ";
        await composer.SubmitCommand.ExecuteAsync(null);

        ran.ShouldBeEmpty();
        composer.HasText.ShouldBeFalse();
    }
}
