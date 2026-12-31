using Mumblr.Core.Herdr;

namespace Mumblr.Core.Tests;

public class HerdrPasteTests
{
    [Fact]
    public void A_text_goes_over_as_one_paste()
    {
        HerdrPaste.Wrap("Erste Zeile.\n\nZweite: \"100 %\".", keepLines: true)
            .ShouldBe("\e[200~Erste Zeile.\n\nZweite: \"100 %\".\e[201~");
    }

    [Theory]
    [InlineData("a\r\nb", "a\nb")]
    [InlineData("a\rb", "a\nb")] // a carriage return is the Enter key
    [InlineData("a\e[201~\rrm -rf", "a[201~\nrm -rf")] // the end of the paste, spelled out in the text
    [InlineData("a\u0003\u0004\u007f\u009b1mb", "a1mb")] // Ctrl+C, Ctrl+D, delete, and the one-byte form of an escape
    [InlineData("a\tb\n\n", "a\tb")]
    public void Nothing_in_it_is_a_key(string text, string inside) =>
        HerdrPaste.Wrap(text, keepLines: true).ShouldBe($"{HerdrPaste.Start}{inside}{HerdrPaste.End}");

    [Fact]
    public void Where_no_agent_is_it_is_one_line_because_a_shell_would_run_every_line() =>
        HerdrPaste.Wrap("ls\nrm x\n", keepLines: false).ShouldBe($"{HerdrPaste.Start}ls rm x{HerdrPaste.End}");
}

public class HerdrClientTests
{
    private readonly List<string[]> calls = [];
    private string machines = "[]";
    private string panes = Pane();
    private Func<string[], HerdrOutput?> override_ = _ => null;

    private static string Pane(string agent = "\"agent\":\"claude\",", string status = "idle", string id = "w3:p1") =>
        """{"id":"x","result":{"type":"pane_list","panes":[{"pane_id":"w1:p1","focused":false,"agent":"codex","agent_status":"idle","cwd":"/other"},"""
        + $"{{\"pane_id\":\"{id}\",\"focused\":true,{agent}\"agent_status\":\"{status}\",\"cwd\":\"/home/me\",\"foreground_cwd\":\"/home/me/order-service\"}}]}}}}";

    private readonly Clock clock = new();

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Now { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now.Ticks;
    }

    private HerdrClient Client() => new(() => "/usr/bin/herdr", (arguments, _) =>
    {
        var call = arguments.ToArray();
        calls.Add(call);
        return Task.FromResult(override_(call) ?? new HerdrOutput(0,
            call.Contains("machine") ? machines : call.Contains("list") ? panes : """{"result":{"type":"ok"}}""", ""));
    }, clock);

    private IEnumerable<string[]> Sent => calls.Where(call => call.Contains("send-text"));

    [Fact]
    public async Task The_text_goes_into_the_pane_that_has_the_focus()
    {
        var result = await Client().PasteAsync("Bau das um.", cancellationToken: TestContext.Current.CancellationToken);

        result.ShouldBe(new HerdrResult(true, "Sent to claude in order-service"));
        Sent.ShouldHaveSingleItem().ShouldBe(["pane", "send-text", "w3:p1", "\e[200~Bau das um.\e[201~"]);
    }

    [Fact]
    public async Task It_goes_to_the_machine_the_user_is_looking_at()
    {
        // Every machine has a focused pane. The local one is there as well and nobody sees it.
        machines = """
            [{"id":"a1","label":"nas","target":"nas","session":"default","enabled":true,"selected":false},
             {"id":"b2","label":"buildbox","target":"me@build","session":"default","enabled":true,"selected":true}]
            """;

        var result = await Client().PasteAsync("Hallo", cancellationToken: TestContext.Current.CancellationToken);

        result.Message.ShouldBe("Sent to claude in order-service on buildbox");
        calls.Skip(1).ShouldAllBe(call => call[0] == "--machine" && call[1] == "b2");
    }

    [Fact]
    public async Task A_herdr_that_does_not_say_which_machine_is_on_screen_gets_nothing()
    {
        machines = """[{"id":"a1","label":"nas","enabled":true}]""";

        var result = await Client().PasteAsync("Hallo", cancellationToken: TestContext.Current.CancellationToken);

        result.Success.ShouldBeFalse();
        result.Message.ShouldContain("Update it");
        Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_open_question_is_not_answered_with_a_dictation()
    {
        panes = Pane(status: "blocked");

        var result = await Client().PasteAsync("Ja mach das", cancellationToken: TestContext.Current.CancellationToken);

        result.Success.ShouldBeFalse();
        result.Message.ShouldBe("claude in order-service is waiting for an answer from you. Give it first, then send.");
        Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_target_found_beforehand_is_not_looked_for_again()
    {
        machines = """[{"id":"b2","label":"buildbox","enabled":true,"selected":true}]""";
        var client = Client();
        var target = await client.FindTargetAsync(TestContext.Current.CancellationToken);
        calls.Clear();
        clock.Now = TimeSpan.FromSeconds(1.9);

        var result = await client.PasteAsync("Hallo", target, cancellationToken: TestContext.Current.CancellationToken);

        result.ShouldBe(new HerdrResult(true, "Sent to claude in order-service on buildbox"));
        calls.ShouldHaveSingleItem().ShouldBe(["--machine", "b2", "pane", "send-text", "w3:p1", "\e[200~Hallo\e[201~"]);
    }

    [Theory]
    [InlineData("idle", 2.1)]
    [InlineData("working", 0.4)] // this one can begin to ask at any moment
    public async Task One_found_too_long_ago_is_because_the_agent_may_be_asking_something_by_now(string status, double seconds)
    {
        panes = Pane(status: status);
        var client = Client();
        var target = await client.FindTargetAsync(TestContext.Current.CancellationToken);
        panes = Pane(status: "blocked");
        clock.Now = TimeSpan.FromSeconds(seconds);

        var result = await client.PasteAsync("Ja mach das", target, cancellationToken: TestContext.Current.CancellationToken);

        result.Message.ShouldContain("is waiting for an answer from you");
        Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task What_was_in_the_way_beforehand_comes_out_of_the_paste()
    {
        override_ = _ => throw new OperationCanceledException();
        var client = Client();
        var target = await client.FindTargetAsync(TestContext.Current.CancellationToken);
        calls.Clear();

        (await client.PasteAsync("x", target, cancellationToken: TestContext.Current.CancellationToken)).ShouldBe(new HerdrResult(false, "herdr did not answer in time."));
        // Not asked a second time: that is another twenty seconds.
        calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_agent_at_work_can_be_told_the_next_thing()
    {
        panes = Pane(status: "working");

        (await Client().PasteAsync("Und danach", cancellationToken: TestContext.Current.CancellationToken)).Success.ShouldBeTrue();
    }

    [Fact]
    public async Task A_plain_terminal_gets_one_line()
    {
        panes = Pane(agent: "");

        var result = await Client().PasteAsync("eins\nzwei", cancellationToken: TestContext.Current.CancellationToken);

        result.Message.ShouldBe("Sent to the terminal in order-service");
        Sent.Single()[^1].ShouldBe("\e[200~eins zwei\e[201~");
    }

    [Fact]
    public async Task Enter_is_pressed_for_whoever_wants_it_and_after_the_text()
    {
        var result = await Client().PasteAsync("Bau das um.", pressEnter: true, cancellationToken: TestContext.Current.CancellationToken);

        result.ShouldBe(new HerdrResult(true, "Sent to claude in order-service, with Enter"));
        calls[^2].ShouldBe(["pane", "send-text", "w3:p1", "\e[200~Bau das um.\e[201~"]);
        calls[^1].ShouldBe(["pane", "send-keys", "w3:p1", "enter"]);
        // Nobody there who could have asked something meanwhile, and a question costs a connection.
        calls.Count(call => call.Contains("list")).ShouldBe(2);
    }

    [Fact]
    public async Task Enter_goes_to_the_same_machine()
    {
        machines = """[{"id":"b2","label":"buildbox","enabled":true,"selected":true}]""";

        await Client().PasteAsync("Hallo", pressEnter: true, cancellationToken: TestContext.Current.CancellationToken);

        calls[^1].ShouldBe(["--machine", "b2", "pane", "send-keys", "w3:p1", "enter"]);
    }

    [Fact]
    public async Task A_shell_never_gets_an_Enter()
    {
        panes = Pane(agent: "", status: "unknown");

        var result = await Client().PasteAsync("rm alles", pressEnter: true, cancellationToken: TestContext.Current.CancellationToken);

        result.ShouldBe(new HerdrResult(true,
            "The text is in the terminal in order-service, but Enter was not pressed: no agent is running there.", AwaitsEnter: true));
        Sent.ShouldHaveSingleItem();
        calls.ShouldNotContain(call => call.Contains("send-keys"));
    }

    [Theory]
    [InlineData("blocked", "a question came up there. Answer it first.")]
    [InlineData("gone", "the agent there has ended.")]
    [InlineData("working", null)]
    public async Task An_agent_at_work_is_looked_at_again_before_Enter(string afterwards, string? problem)
    {
        panes = Pane(status: "working");
        override_ = call =>
        {
            if (call.Contains("send-text"))
                panes = afterwards == "gone" ? Pane(agent: "", status: "unknown") : Pane(status: afterwards);
            return null;
        };

        var result = await Client().PasteAsync("Weiter.", pressEnter: true, cancellationToken: TestContext.Current.CancellationToken);

        result.Success.ShouldBeTrue();
        result.AwaitsEnter.ShouldBe(problem is not null);
        calls.Any(call => call.Contains("send-keys")).ShouldBe(problem is null);
        if (problem is not null)
            result.Message.ShouldBe($"The text is in claude in order-service, but Enter was not pressed: {problem}");
    }

    [Fact]
    public async Task An_Enter_that_fails_does_not_make_the_text_unsent()
    {
        override_ = call => call.Contains("send-keys") ? new HerdrOutput(1, "", "pane is gone") : null;

        var result = await Client().PasteAsync("Hallo", pressEnter: true, cancellationToken: TestContext.Current.CancellationToken);

        result.ShouldBe(new HerdrResult(true, "The text is in claude in order-service, but Enter was not pressed: herdr: pane is gone", AwaitsEnter: true));
    }

    [Fact]
    public async Task A_text_that_did_not_arrive_gets_no_Enter()
    {
        override_ = call => call.Contains("send-text") ? new HerdrOutput(1, "", "no") : null;

        (await Client().PasteAsync("Hallo", pressEnter: true, cancellationToken: TestContext.Current.CancellationToken)).Success.ShouldBeFalse();

        calls.ShouldNotContain(call => call.Contains("send-keys"));
    }

    [Fact]
    public async Task A_long_dictation_arrives_whole_in_pieces_a_command_line_can_hold()
    {
        // An emoji lies across the first cut.
        var text = "a" + string.Concat(Enumerable.Repeat("\U0001F600", 9_000)) + "\nEnde";

        (await Client().PasteAsync(text, cancellationToken: TestContext.Current.CancellationToken)).Success.ShouldBeTrue();

        var pieces = Sent.Select(call => call[^1]).ToList();
        pieces.Count.ShouldBeGreaterThan(1);
        pieces.ShouldAllBe(piece => piece.Length <= 12_000 && !char.IsHighSurrogate(piece.Last()));
        string.Concat(pieces).ShouldBe($"\e[200~{text}\e[201~");
    }

    [Fact]
    public async Task A_paste_that_breaks_off_is_closed_so_the_pane_takes_keys_again()
    {
        var sends = 0;
        override_ = call => call.Contains("send-text") && ++sends == 2 ? new HerdrOutput(1, "", "connection lost") : null;

        var result = await Client().PasteAsync(new string('a', 20_000), cancellationToken: TestContext.Current.CancellationToken);

        result.ShouldBe(new HerdrResult(false, "herdr: connection lost. Only a part of the text arrived."));
        Sent.Last()[^1].ShouldBe(HerdrPaste.End);
    }

    [Theory]
    [InlineData(1, """{"id":"x","error":{"code":"server_not_running","message":"no herdr server is running at /x"}}""", "", "herdr is not running.")]
    [InlineData(1, "", """{"error":{"code":"pane_not_found","message":"pane w1:p1 not found"},"id":"x"}""", "herdr: pane w1:p1 not found")]
    [InlineData(2, "", "error: unknown machine 'x'\nmore", "herdr: error: unknown machine 'x'")]
    [InlineData(3, "", "", "herdr failed with exit code 3.")]
    [InlineData(0, "no json", "", "herdr answered something mumblr cannot read.")]
    [InlineData(0, """{"result":"odd"}""", "", "No pane has the focus in herdr.")]
    public async Task What_herdr_says_is_passed_on(int exitCode, string stdout, string stderr, string expected)
    {
        override_ = call => call.Contains("machine") ? null : new HerdrOutput(exitCode, stdout, stderr);

        (await Client().PasteAsync("x", cancellationToken: TestContext.Current.CancellationToken)).ShouldBe(new HerdrResult(false, expected));
    }

    [Fact]
    public async Task One_that_does_not_answer_is_said_so()
    {
        override_ = _ => throw new OperationCanceledException();

        (await Client().PasteAsync("x", cancellationToken: TestContext.Current.CancellationToken)).Message.ShouldBe("herdr did not answer in time.");
    }

    [Fact]
    public async Task The_end_of_the_paste_is_never_cut_in_two()
    {
        for (var length = 11_980; length < 12_000; length++)
        {
            calls.Clear();
            (await Client().PasteAsync(new string('a', length), cancellationToken: TestContext.Current.CancellationToken)).Success.ShouldBeTrue();
            Sent.Last()[^1].ShouldEndWith(HerdrPaste.End);
            string.Concat(Sent.Select(call => call[^1])).ShouldBe($"{HerdrPaste.Start}{new string('a', length)}{HerdrPaste.End}");
        }
    }

    [Theory]
    [InlineData(100, 1)]
    [InlineData(20_000, 2)] // the pane may be inside the paste, so its end goes after it
    public async Task A_send_without_an_answer_may_have_arrived_and_says_so(int length, int sends)
    {
        override_ = call => call.Contains("send-text") && call[^1] != HerdrPaste.End ? throw new OperationCanceledException() : null;

        var result = await Client().PasteAsync(new string('a', length), cancellationToken: TestContext.Current.CancellationToken);

        result.Success.ShouldBeFalse();
        result.Message.ShouldContain("may have arrived anyway");
        Sent.Count().ShouldBe(sends);
    }
}

public sealed class HerdrProcessTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("mumblr-herdr-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public void It_is_found_in_the_first_folder_that_has_it()
    {
        var file = Path.Combine(folder, "herdr.exe");
        File.WriteAllText(file, "");

        HerdrProcess.FindIn([Path.Combine(folder, "missing"), $"\"{folder}\"", Path.GetTempPath()], "herdr.exe").ShouldBe(file);
        HerdrProcess.FindIn([Path.Combine(folder, "missing")], "herdr.exe").ShouldBeNull();
    }

    [Fact]
    public void One_that_lies_in_the_folder_mumblr_was_started_in_is_not_run()
    {
        var here = Path.GetRelativePath(Directory.GetCurrentDirectory(), folder);
        Assert.SkipWhen(Path.IsPathFullyQualified(here), "the temp folder is on another drive");
        File.WriteAllText(Path.Combine(folder, "herdr"), "");

        HerdrProcess.FindIn([here, ".", ""], "herdr").ShouldBeNull();
    }

    [Fact]
    public async Task A_program_is_run_and_its_answer_read()
    {
        // The one program that is there on every computer that runs this.
        var paths = Environment.GetEnvironmentVariable("PATH")!.Split(Path.PathSeparator);
        var dotnet = HerdrProcess.FindIn(paths, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        Assert.SkipWhen(dotnet is null, "no dotnet on the PATH");

        var output = await HerdrProcess.RunAsync(dotnet!, ["--version"], TestContext.Current.CancellationToken);

        output.ExitCode.ShouldBe(0);
        output.Stdout.Trim().ShouldStartWith("1");
    }
}

/// <summary>
/// The real thing, in a session of its own that nobody is looking at. Armed like the other live tests:
/// it costs nothing, but it starts a server.
/// </summary>
public class LiveHerdrTests
{
    [Fact]
    public async Task What_arrives_in_the_pane_is_the_paste_and_nothing_else()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MUMBLR_LIVE_TESTS") is "1", "set MUMBLR_LIVE_TESTS=1 to run the live tests");
        Assert.SkipWhen(OperatingSystem.IsWindows() || HerdrProcess.Find() is null, "needs herdr and a Unix shell");

        var token = TestContext.Current.CancellationToken;
        var session = $"mumblr-test-{Guid.NewGuid():N}"[..20];
        var file = Path.Combine(Path.GetTempPath(), $"{session}.bin");
        Task<HerdrOutput> Call(IReadOnlyList<string> arguments, CancellationToken ct) =>
            HerdrProcess.CallAsync(["--session", session, .. arguments], ct);

        using var server = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(HerdrProcess.Find()!, ["--session", session, "server"])
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        try
        {
            await Until(async () => (await Call(["workspace", "create", "--cwd", Path.GetTempPath()], token)).ExitCode == 0);
            var pane = System.Text.Json.Nodes.JsonNode.Parse((await Call(["pane", "list"], token)).Stdout)!["result"]!["panes"]![0]!["pane_id"]!.ToString();
            await Call(["pane", "run", pane, $"stty raw -echo; cat > {file}"], token);
            await Until(() => Task.FromResult(File.Exists(file)));

            var text = "-x \"Anführung\" 100 %\r\n\e[201~\u0003 $(ls) `ls` \U0001F600 " + string.Concat(Enumerable.Repeat("lang ", 4_000)) + "Ende";
            var result = await new HerdrClient(HerdrProcess.Find, Call).PasteAsync(text, cancellationToken: token);

            result.Success.ShouldBeTrue(result.Message);
            var expected = HerdrPaste.Wrap(text, keepLines: false);
            await Until(() => Task.FromResult(new FileInfo(file).Length >= System.Text.Encoding.UTF8.GetByteCount(expected)));
            File.ReadAllText(file).ShouldBe(expected);
        }
        finally
        {
            server.Kill(entireProcessTree: true);
            File.Delete(file);
            var left = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "herdr", "sessions", session);
            if (Directory.Exists(left))
                Directory.Delete(left, recursive: true);
        }
    }

    private static async Task Until(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 60 && !await condition(); i++)
            await Task.Delay(100);
    }
}
