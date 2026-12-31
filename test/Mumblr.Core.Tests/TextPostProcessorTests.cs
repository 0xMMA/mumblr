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
            ["code"] = "Kode",
            ["clod code"] = "Claude C",
        });

        processor.Apply("clod code").ShouldBe("Claude C");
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
        [" bridog "] = "Bridork",
        ["hörder"] = "Herdr",
        ["cloud code"] = "Claude Code",
        ["visual studio code"] = "VS Code",
        ["dot net"] = ".NET",
        ["cuber netes"] = "K8s",
        ["kumulus"] = "Cumulo",
        ["zirrus"] = "Cirrus",
        ["latek"] = "LaTeX",
        ["grandmar"] = "Grandma\u00DF",
        ["jatz"] = "Jazz",
        ["sabine"] = "Quarz",
        ["pyton"] = "Python",
        ["c sharp"] = "C#",
        ["auf gabe"] = "- Aufgabe",
        ["leer stelle"] = "Leerstelle ",
        ["zwei zeilen"] = "Zwei\nZeilen",
    });

    [Theory]
    [InlineData("Bridogs Fenster", "Bridorks Fenster")]
    [InlineData("BRIDOGS", "Bridorks")]
    [InlineData("bridog's", "Bridork's")]
    [InlineData("die Cloud Codes", "die Claude Codes")]
    [InlineData("das Cloud-Codes-Fenster", "das Claude-Codes-Fenster")]
    [InlineData("Pytons Zen", "Pythons Zen")]
    [InlineData("das Fenster des Hörders.", "das Fenster des Herdrs.")]
    public void A_name_keeps_its_s(string heard, string meant) => Names.Apply(heard).ShouldBe(meant);

    [Theory]
    [InlineData("Kumuluss")]
    [InlineData("Cuber Netess")]
    [InlineData("Lateks")]
    [InlineData("Grandmars")]
    [InlineData("Sabines")]
    public void What_ends_in_an_s_gets_no_other(string heard) => Names.Apply(heard).ShouldBe(heard);

    [Theory]
    [InlineData("das Hörder-Fenster", "das Herdr-Fenster")]
    [InlineData("das Cloud-Code-Fenster", "das Claude-Code-Fenster")]
    [InlineData("mein Test-Cloud-Code", "mein Test-Claude-Code")]
    [InlineData("Cloud-Code- und Codex-Fenster", "Claude-Code- und Codex-Fenster")]
    [InlineData("in Cloud-Code, dann", "in Claude-Code, dann")]
    [InlineData("in Cloud Code dann", "in Claude Code dann")]
    [InlineData("Visual-Studio-Code-Fenster", "VS-Code-Fenster")]
    [InlineData("Visual-Studio Code", "Visual-Studio Code")]
    [InlineData("Dot-Net-Projekt", ".NET-Projekt")]
    [InlineData("C-Sharp-Projekt", "C#-Projekt")]
    [InlineData("Auf-Gabe-Liste", "Auf-Gabe-Liste")]
    [InlineData("Leer-Stelle-Taste", "Leer-Stelle-Taste")]
    [InlineData("Zwei-Zeilen-Text", "Zwei-Zeilen-Text")]
    public void The_hyphens_stay_as_they_were_heard(string heard, string meant) => Names.Apply(heard).ShouldBe(meant);

    [Theory]
    [InlineData("Hörderfenster")]
    [InlineData("Bridogsfenster")]
    [InlineData("Unbridog")]
    public void A_compound_in_one_word_is_left_alone(string heard) => Names.Apply(heard).ShouldBe(heard);

    /// <summary>A list like people have one, and what was right before the two forms were known.</summary>
    [Theory]
    [InlineData("info@cloud-code.de und cloud-code.md")]
    [InlineData("docker-compose up mit docker-compose.yml, Docker-Compose.yml")]
    [InlineData("dotnet build --no-build")]
    [InlineData("feat/vertical-slice")]
    [InlineData("End-to-End-Test, ganz End-to-End")]
    [InlineData("4-5 Stunden am 2026-1-1")]
    [InlineData("die Neue-Zeile-Taste")]
    [InlineData("ein Wie-Gesagt-Satz")]
    [InlineData("Visual-Studio- und Rider-Fenster")]
    [InlineData("links davon, teils falls abends")]
    [InlineData("Bis Freitag, besser als ich. Das ist es. Its a test.")]
    [InlineData("Klaus hat angerufen")]
    [InlineData("Wir nehmen Postgres")]
    [InlineData("Windows und GitHub Actions")]
    [InlineData("Postgres-Server, Windows-Terminal, Kubernetes-Actions")]
    [InlineData("Hör das bitte an. Ja was machen wir? Der Clou des Ganzen. Gut habs gesehen")]
    [InlineData("zwei Branches, drei Crashes")]
    public void What_was_right_stays_as_it_is(string text) => new TextPostProcessor(new Dictionary<string, string>
    {
        ["cloud code"] = "Claude Code",
        ["docker compose"] = "Docker Compose",
        ["no build"] = "No Build",
        ["vertical slice"] = "Vertical Slice",
        ["end to end"] = "End to End",
        ["4 5"] = "4.5",
        ["1 1"] = "1:1",
        ["neue zeile"] = "\n",
        ["wie gesagt"] = "",
        ["visual studio"] = "Visual Studio",
        ["link"] = "Link",
        ["teil"] = "Teil",
        ["abend"] = "Abend",
        ["bi"] = "BI",
        ["al"] = "AL",
        ["da"] = "DA",
        ["it"] = "IT",
        ["klau"] = "Claude",
        ["postgre"] = "PostgreSQL",
        ["postgres"] = "Postgres",
        ["windos"] = "Windows",
        ["window"] = "Fenster",
        ["get hub actions"] = "GitHub Actions",
        ["action"] = "Aktion",
        ["windos terminal"] = "Windows-Terminal",
        ["hör da"] = "herdr",
        ["ja wa"] = "Java",
        ["clou de"] = "Claude",
        ["gut hab"] = "GitHub",
        ["branche"] = "Branch",
        ["crashe"] = "Crash",
    }).Apply(text).ShouldBe(text);

    [Fact]
    public void What_an_entry_makes_is_no_form_of_another()
    {
        var processor = new TextPostProcessor(new Dictionary<string, string>
        {
            ["windos terminal"] = "Windows-Terminal",
            ["window"] = "Fenster",
        });

        processor.Apply("im Windos Terminal").ShouldBe("im Windows-Terminal");
    }

    [Fact]
    public void An_entry_of_its_own_comes_first()
    {
        var processor = new TextPostProcessor(new Dictionary<string, string>
        {
            ["cloud code"] = "Claude Code",
            ["cloud-code"] = "Claude CLI",
            ["bridog"] = "Bridork",
            ["bridogs"] = "Die Bridorks",
        });

        processor.Apply("Cloud-Code und Bridogs").ShouldBe("Claude CLI und Die Bridorks");
    }
}
