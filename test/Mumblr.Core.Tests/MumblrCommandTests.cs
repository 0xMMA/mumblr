using Mumblr.Core.CommandLine;
using Mumblr.Core.Config;

namespace Mumblr.Core.Tests;

/// <summary>What `mumblr` answers in a terminal. That it gets there from every shell is checked on Windows, by check-commands.ps1.</summary>
public sealed class MumblrCommandTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("mumblr-command-").FullName;
    private readonly StringWriter output = new();
    private readonly StringWriter error = new();

    public MumblrCommandTests() => Write(config =>
    {
        config.Keyterms = ["Aspire", "herdr"];
        config.Dictionary = new() { ["Cloud Code"] = "Claude Code" };
    });

    public void Dispose() => TestDirectories.Delete(folder);

    private ConfigStore Store => new(Path.Combine(folder, "config.json"));
    private MumblrConfig Saved => Store.Load();

    private void Write(Action<MumblrConfig> change)
    {
        var config = Store.Load();
        change(config);
        Store.Save(config);
    }

    private int? Run(params string[] args)
    {
        output.GetStringBuilder().Clear();
        error.GetStringBuilder().Clear();
        return MumblrCommand.Run(args, Store, "1.2.3", output, error);
    }

    private string[] Said => output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    private string Complaint => error.ToString().TrimEnd();

    [Theory]
    [InlineData]
    [InlineData(".")]
    [InlineData("docs")]
    [InlineData("./keyterms")]
    [InlineData(@".\keyterms")]
    [InlineData(@"C:\keyterms")]
    public void A_folder_opens_a_window(params string[] args)
    {
        Run(args).ShouldBeNull();
        Said.ShouldBeEmpty();
        Complaint.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("-?")]
    [InlineData("/?")]
    [InlineData("-h")]
    [InlineData("--HELP")]
    [InlineData("help")]
    [InlineData("keyterms", "--help")]
    [InlineData("keyterms", "add", "-?")]
    [InlineData("replacements", "-h")]
    [InlineData("/help")]
    public void Help_is_where_people_look_for_it(params string[] args)
    {
        Run(args).ShouldBe(MumblrCommand.Done);

        Said[0].ShouldBe("mumblr 1.2.3 - think out loud, get a prompt");
        output.ToString().ShouldContain("mumblr keyterms add \"Vallaki\"");
        Said.ShouldAllBe(line => line.Length <= 84 && line.All(char.IsAscii));
        Saved.Keyterms.ShouldBe(["Aspire", "herdr"]);
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("-x", "keyterms")]
    [InlineData("keyterms", "add")]
    [InlineData("keyterms", "--top")]
    [InlineData("keyterms", "remove", "--top", "Aspire")]
    [InlineData("keyterms", "add", "--first", "Neu")]
    [InlineData("keyterms", "Neu")]
    [InlineData("replacements", "add", "nur eins")]
    [InlineData("replacements", "add", "eins", "zwei", "drei")]
    [InlineData("replacements", "add", " ", "zwei")]
    [InlineData("replacements", "remove")]
    [InlineData("replacements", "Cloud Code")]
    [InlineData("add", "Vallaki")]
    [InlineData("my", "folder")]
    public void What_makes_no_sense_changes_nothing_and_says_where_to_look(params string[] args)
    {
        Run(args).ShouldBe(MumblrCommand.NotUnderstood);

        Said.ShouldBeEmpty();
        Complaint.ShouldEndWith("See mumblr --help.");
        Saved.Keyterms.ShouldBe(["Aspire", "herdr"]);
        Saved.Dictionary.Count.ShouldBe(1);
    }

    [Fact]
    public void The_version_is_nothing_but_the_version()
    {
        Run("--version").ShouldBe(MumblrCommand.Done);
        Said.ShouldBe(["1.2.3"]);
    }

    [Theory]
    [InlineData("keyterms")]
    [InlineData("keyterms", "list")]
    [InlineData("KEYTERMS")]
    [InlineData("keyterm")]
    public void Keyterms_are_listed_one_to_a_line(params string[] args)
    {
        Run(args).ShouldBe(MumblrCommand.Done);
        Said.ShouldBe(["Aspire", "herdr"]);
    }

    [Fact]
    public void Keyterms_are_added_at_the_end()
    {
        Run("keyterms", "add", " Vallaki ", "D&D", "Ezmerelda d\u2019Avenir").ShouldBe(MumblrCommand.Done);

        Saved.Keyterms.ShouldBe(["Aspire", "herdr", "Vallaki", "D&D", "Ezmerelda d\u2019Avenir"]);
        Said.ShouldBe(["Added Vallaki.", "Added D&D.", "Added Ezmerelda d\u2019Avenir.", "5 keyterms, from the next recording on."]);
    }

    [Fact]
    public void A_list_in_one_pair_of_quotes_is_still_a_list()
    {
        Run("keyterms", "add", "Vallaki\r\n  Krezk\n\nBarovia\tRahadin\n").ShouldBe(MumblrCommand.Done);
        Saved.Keyterms.ShouldBe(["Aspire", "herdr", "Vallaki", "Krezk", "Barovia", "Rahadin"]);

        Run("keyterms", "remove", "Krezk\nBarovia").ShouldBe(MumblrCommand.Done);
        Saved.Keyterms.ShouldBe(["Aspire", "herdr", "Vallaki", "Rahadin"]);
        Run("keyterms", "add", "").ShouldBe(MumblrCommand.Refused);
    }

    [Fact]
    public void One_that_begins_on_a_line_of_its_own_is_no_mistake()
    {
        Run("keyterms", "add", "\nVallaki\nKrezk\n").ShouldBe(MumblrCommand.Done);
        Complaint.ShouldBeEmpty();
        Saved.Keyterms.ShouldBe(["Aspire", "herdr", "Vallaki", "Krezk"]);

        Run("keyterms", "remove", "\nVallaki\nKrezk\n").ShouldBe(MumblrCommand.Done);
        Complaint.ShouldBeEmpty();
        Saved.Keyterms.ShouldBe(["Aspire", "herdr"]);
    }

    [Fact]
    public void Or_at_the_top_in_the_order_they_were_said()
    {
        Run("keyterms", "add", "--top", "Vallaki", "HERDR", "Krezk", "vallaki").ShouldBe(MumblrCommand.Done);

        Saved.Keyterms.ShouldBe(["Vallaki", "HERDR", "Krezk", "Aspire"]);
    }

    [Fact]
    public void One_that_is_there_is_no_mistake_and_another_spelling_a_correction()
    {
        Run("keyterms", "add", "Aspire", "Herdr").ShouldBe(MumblrCommand.Done);

        Saved.Keyterms.ShouldBe(["Aspire", "Herdr"]);
        Said.ShouldBe(["Aspire was there already.", "Changed herdr to Herdr.", "2 keyterms, from the next recording on."]);
    }

    [Fact]
    public void One_that_ElevenLabs_does_not_take_is_named_and_the_others_go_in()
    {
        Run("keyterms", "add", "List<string>", "Vallaki", new string('x', 51), "eins zwei drei vier f\u00FCnf sechs").ShouldBe(MumblrCommand.Refused);

        Saved.Keyterms.ShouldBe(["Aspire", "herdr", "Vallaki"]);
        Complaint.Split(Environment.NewLine).Length.ShouldBe(3);
        Complaint.ShouldStartWith("\"List<string>\" was not added. A keyterm has at most 5 words and 50 characters, and none of < > { } [ ] \\");
    }

    [Fact]
    public void Keyterms_are_removed_in_whatever_case()
    {
        Run("keyterms", "remove", "aspire").ShouldBe(MumblrCommand.Done);
        Saved.Keyterms.ShouldBe(["herdr"]);

        Run("keyterms", "remove", "herdr", "Nichts").ShouldBe(MumblrCommand.Refused);
        Saved.Keyterms.ShouldBeEmpty();
        Said.ShouldBe(["Removed herdr."]);
        Complaint.ShouldBe("Nichts is not in the list.");
    }

    [Fact]
    public void Replacements_are_added_changed_listed_and_removed()
    {
        Run("replacements", "add", "Wallachie", "Vallaki").ShouldBe(MumblrCommand.Done);
        Said.ShouldBe(["Wallachie -> Vallaki: added."]);

        // Found in whatever case, so a second one beside it would be a toss-up.
        Run("replacements", "add", "cloud code", "Claude").ShouldBe(MumblrCommand.Done);
        Said.ShouldBe(["Cloud Code -> Claude: changed, it was Claude Code."]);
        Run("replacements", "add", "-", "Strich").ShouldBe(MumblrCommand.Done);

        Run("replacements").ShouldBe(MumblrCommand.Done);
        Said.ShouldBe(["Cloud Code -> Claude", "Wallachie -> Vallaki", "- -> Strich"]);

        Run("replacements", "remove", "CLOUD CODE", "-").ShouldBe(MumblrCommand.Done);
        Saved.Dictionary.ShouldBe(new Dictionary<string, string> { ["Wallachie"] = "Vallaki" });
    }

    [Fact]
    public void With_nothing_in_its_place_a_word_is_taken_out()
    {
        Run("replacements", "add", "\u00E4hm", "").ShouldBe(MumblrCommand.Done);
        Saved.Dictionary["\u00E4hm"].ShouldBeEmpty();
    }

    [Theory]
    [InlineData("keyterms")]
    [InlineData("keyterms", "add", "Vallaki")]
    [InlineData("replacements", "remove", "Cloud Code")]
    public void A_settings_file_that_cannot_be_read_is_left_alone(params string[] args)
    {
        File.WriteAllText(Store.ConfigPath, "{ \"keyterms\": [ \"a\" ");

        Run(args).ShouldBe(MumblrCommand.Refused);

        // An agent reads it, and would do what it is told.
        Complaint.ShouldStartWith("There is a mistake in the settings file, and nothing was done. Do not delete it");
        Complaint.ShouldContain(Store.ConfigPath);
        File.ReadAllText(Store.ConfigPath).ShouldBe("{ \"keyterms\": [ \"a\" ");
    }

    [Fact]
    public async Task Several_at_once_do_not_take_each_other_back()
    {
        // An agent likes to do things in parallel.
        await Task.WhenAll(Enumerable.Range(1, 30).Select(i => Task.Run(() =>
            MumblrCommand.Run(["keyterms", "add", $"Ort {i}"], Store, "1.2.3", TextWriter.Null, TextWriter.Null).ShouldBe(MumblrCommand.Done))));

        Saved.Keyterms.Count.ShouldBe(32);
    }

    [Fact]
    public async Task A_window_that_is_just_reading_the_file_is_waited_for()
    {
        // On Windows it cannot be replaced meanwhile. Every open window reads it after every change.
        var reading = new FileStream(Store.ConfigPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var adding = Task.Run(() => Run("keyterms", "add", "Vallaki"), TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        reading.Dispose();

        (await adding).ShouldBe(MumblrCommand.Done);
        Saved.Keyterms.ShouldContain("Vallaki");
    }

    [Theory]
    [InlineData("keyterms")]
    [InlineData("keyterms", "add", "Vallaki")]
    public async Task One_that_somebody_has_open_is_not_called_broken(params string[] args)
    {
        var holding = new FileStream(Store.ConfigPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var running = Task.Run(() => Run(args), TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        holding.Dispose();
        (await running).ShouldBe(MumblrCommand.Done);

        // And one who does not let go.
        using (new FileStream(Store.ConfigPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Run(args).ShouldBe(MumblrCommand.Refused);
        Complaint.ShouldNotContain("mistake");
        Complaint.ShouldNotBeEmpty();
    }

    [Fact]
    public void Nothing_is_written_when_nothing_has_changed()
    {
        var before = File.GetLastWriteTimeUtc(Store.ConfigPath);
        Run("keyterms", "add", "Aspire");
        Run("replacements", "add", "Cloud Code", "Claude Code");
        File.GetLastWriteTimeUtc(Store.ConfigPath).ShouldBe(before);
    }
}
