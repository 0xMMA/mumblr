using Mumblr.Core.Skills;

namespace Mumblr.Core.Tests;

public class SkillFileTests
{
    [Fact]
    public void Reads_the_keys_and_the_text_below_them()
    {
        var file = SkillFile.Parse("---\nname: humanizer\ndescription: Remove signs of AI writing\n---\n\n# Humanizer\n\nDo it.\n");

        file.Get("description").ShouldBe("Remove signs of AI writing");
        file.Body.ShouldBe("# Humanizer\n\nDo it.");
    }

    [Theory]
    [InlineData("description: >\n  One line\n  and another\nname: x", "One line and another")]
    [InlineData("description: |-\n  One line\n  and another\nname: x", "One line and another")]
    [InlineData("description: One line\n  and another\nname: x", "One line and another")]
    [InlineData("description: \"Say \\\"hi\\\": it works\"", "Say \"hi\": it works")]
    [InlineData("description: 'It''s fine'", "It's fine")]
    [InlineData("Description: Upper case key", "Upper case key")]
    [InlineData("description: One line # and a note to self", "One line")]
    [InlineData("description: \"Issue #3 # is part of it\"", "Issue #3 # is part of it")]
    public void A_description_comes_in_every_shape_yaml_allows(string frontmatter, string expected) =>
        SkillFile.Parse($"---\n{frontmatter}\n---\nBody").Get("description").ShouldBe(expected);

    [Fact]
    public void Windows_line_endings_and_a_byte_order_mark_change_nothing()
    {
        var file = SkillFile.Parse("\uFEFF---\r\ndescription: Hello\r\n---\r\nBody\r\n");

        file.Get("description").ShouldBe("Hello");
        file.Body.ShouldBe("Body");
    }

    [Theory]
    [InlineData("Just a command.")]
    [InlineData("---\nnever closed: at all\nJust a command.")]
    [InlineData("")]
    public void Without_frontmatter_everything_is_the_instruction(string content)
    {
        var file = SkillFile.Parse(content);

        file.Keys.ShouldBeEmpty();
        file.Body.ShouldBe(content);
    }

    [Fact]
    public void A_nested_key_does_not_pass_for_a_top_level_one()
    {
        SkillFile.Parse("---\nmetadata:\n  description: inner\n---\nBody").Get("description").ShouldBeNull();
    }
}

public sealed class SkillCatalogTests : IDisposable
{
    private readonly string claude = Directory.CreateTempSubdirectory("mumblr-claude-").FullName;

    private void Write(string path, string content)
    {
        var full = Path.Combine(claude, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private void Skill(string path, string description = "Does something") =>
        Write(Path.Combine(path, "SKILL.md"), $"---\ndescription: {description}\n---\nInstructions of {path}");

    private List<string> Names() => [.. new SkillCatalog(claude).List().Select(command => command.Name)];

    [Fact]
    public void Without_Claude_Code_there_are_still_the_two_shipped_commands()
    {
        new SkillCatalog(Path.Combine(claude, "nowhere")).List().Select(c => c.Name).ShouldBe(["grammar", "prompt"]);
    }

    [Fact]
    public void Lists_the_users_own_skills_and_commands_behind_the_shipped_two()
    {
        Skill("skills/zebra");
        Write("commands/github/pr-review.md", "Review it.");
        Write("commands/apple.md", "Peel it.");

        Names().ShouldBe(["grammar", "prompt", "apple", "github:pr-review", "zebra"]);
    }

    [Fact]
    public void An_own_grammar_skill_takes_the_place_of_the_shipped_one()
    {
        Skill("skills/Grammar", "My way");

        var first = new SkillCatalog(claude).List()[0];

        Names().Count.ShouldBe(2);
        first.IsShipped.ShouldBeFalse();
        first.Description.ShouldBe("My way");
    }

    [Fact]
    public void Offers_the_skills_of_an_enabled_plugin_and_of_no_other()
    {
        var on = Path.Combine(claude, "cache", "on");
        var off = Path.Combine(claude, "cache", "off");
        Skill(Path.Combine(on, "skills", "compress"));
        Skill(Path.Combine(off, "skills", "hidden"));
        Write("plugins/installed_plugins.json", System.Text.Json.JsonSerializer.Serialize(new
        {
            plugins = new Dictionary<string, object[]>
            {
                ["caveman@market"] = [new { installPath = on }],
                ["quiet@market"] = [new { installPath = off }],
            },
        }));
        Write("settings.json", """{"enabledPlugins":{"caveman@market":true,"quiet@market":false}}""");

        Names().ShouldBe(["grammar", "prompt", "caveman:compress"]);
    }

    [Fact]
    public void A_synced_plugin_is_taken_in_its_newest_copy_only()
    {
        Skill("plugins/synced/account/humanizer/skills/humanizer", "old");
        Skill("plugins/synced/account/humanizer~g2/skills/humanizer", "newer");
        Skill("plugins/synced/account/humanizer~g10/skills/humanizer", "newest");

        var humanizer = new SkillCatalog(claude).List().Single(c => c.Name == "humanizer:humanizer");
        humanizer.Description.ShouldBe("newest");
    }

    [Fact]
    public void Leaves_out_what_Claude_Code_would_not_offer_either()
    {
        Skill("skills/.trash/old");
        Write("skills/background/SKILL.md", "---\nuser-invocable: false\n---\nKnow this.");
        Write("skills/empty/SKILL.md", "---\ndescription: nothing below\n---\n");
        Directory.CreateDirectory(Path.Combine(claude, "skills", "no-file"));

        Names().ShouldBe(["grammar", "prompt"]);
    }

    [Fact]
    public void A_file_name_with_a_space_becomes_a_name_that_can_be_typed()
    {
        Write("commands/my shorter.md", "Make it shorter.");

        new SkillCatalog(claude).List().Select(command => command.Name).ShouldContain("my-shorter");
    }

    [Fact]
    public void A_folder_that_cannot_be_opened_costs_only_itself()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "Needs permissions that hold.");

        Write("commands/shorter.md", "Make it shorter.");
        Write("commands/locked/other.md", "x");
        var locked = Path.Combine(claude, "commands", "locked");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(locked, UnixFileMode.None);

        try
        {
            new SkillCatalog(claude).List().Select(command => command.Name).ShouldContain("shorter");
        }
        finally
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void Broken_bookkeeping_costs_the_plugins_and_nothing_else()
    {
        Skill("skills/mine");
        Write("settings.json", "{ not json");
        Write("plugins/installed_plugins.json", """{"plugins":["a list, all of a sudden"]}""");

        Names().ShouldBe(["grammar", "prompt", "mine"]);
    }

    [Fact]
    public void A_description_is_cut_to_the_part_that_fits_a_menu()
    {
        Skill("skills/a", "Fixes e.g. typos. Use when the user asks for it, or when they do not.");
        Skill("skills/b", new string('x', 400));
        Write("commands/c.md", "# Count the words\n\nAll of them.");

        var all = new SkillCatalog(claude).List().ToDictionary(c => c.Name, c => c.Description);
        all["b"].Length.ShouldBeLessThanOrEqualTo(141);
        all["c"].ShouldBe("Count the words");
    }

    public void Dispose() => TestDirectories.Delete(claude);
}

public sealed class SlashCommandTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("mumblr-skill-").FullName;

    private SlashCommand Skill(string content)
    {
        var path = Path.Combine(directory, "SKILL.md");
        File.WriteAllText(path, content);
        return new SlashCommand("mine", "Mine", Path: path);
    }

    [Fact]
    public void A_shipped_command_is_its_text_and_what_was_typed_after_it()
    {
        ShippedCommands.Grammar.Compose("  ").ShouldBe(ShippedCommands.Grammar.Text);
        ShippedCommands.Grammar.Compose(" but keep the last line ").ShouldEndWith("The author adds: but keep the last line");
    }

    [Fact]
    public void A_skill_is_handed_over_as_text_without_its_frontmatter()
    {
        var instruction = Skill("---\ndescription: secret\n---\nMake it rhyme.").Compose("gently");

        instruction.ShouldContain("Make it rhyme.");
        instruction.ShouldContain("The author adds: gently");
        instruction.ShouldContain($"directory=\"{directory}\"");
        instruction.ShouldNotContain("secret");
    }

    [Fact]
    public void A_skill_that_says_where_the_words_go_gets_them_there_and_only_there()
    {
        var instruction = Skill("Translate to $ARGUMENTS.").Compose("French");

        instruction.ShouldContain("Translate to French.");
        instruction.ShouldNotContain("The author adds");
    }

    [Fact]
    public void An_edited_skill_is_read_again()
    {
        var skill = Skill("First.");
        skill.Compose(string.Empty).ShouldContain("First.");

        Skill("Second.");
        skill.Compose(string.Empty).ShouldContain("Second.");
    }

    [Fact]
    public void A_skill_that_is_not_text_fails_instead_of_running_in_half()
    {
        var skill = Skill("x");
        File.WriteAllBytes(skill.Path!, [0x48, 0xFF, 0xFE, 0x48]);

        Should.Throw<Exception>(() => skill.Compose(string.Empty));
    }

    public void Dispose() => TestDirectories.Delete(directory);
}
