using System.Text.Json;
using Mumblr.Core.Audio;
using Mumblr.Core.Stt;

namespace Mumblr.Core.Tests;

/// <summary>Covers what actually goes over the wire, against a local stand-in for ElevenLabs.</summary>
public class BatchSttProtocolTests
{
    private static SttSessionOptions Options(string baseUrl) => new()
    {
        ModelId = "scribe_v2",
        BaseUrl = baseUrl,
        Keyterms = ["Aspire", "Shouldly"],
        NoVerbatim = true,
    };

    [Fact]
    public async Task Posts_the_take_as_a_wav_and_returns_the_text()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        using var http = new HttpClient();
        await using var engine = new ElevenLabsBatchSttEngine(http, () => "test-key");

        var pcm = new byte[3200];
        var text = await engine.TranscribeAsync(pcm, Options(server.BaseUrl));

        text.ShouldBe("hallo aus dem Test");
        server.ApiKeyHeader.ShouldBe("test-key");
        server.UploadedWav.Length.ShouldBe(44 + pcm.Length);
        System.Text.Encoding.ASCII.GetString(server.UploadedWav, 0, 4).ShouldBe("RIFF");
    }

    [Fact]
    public async Task Sends_the_model_no_verbatim_and_keyterms()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        using var http = new HttpClient();
        await using var engine = new ElevenLabsBatchSttEngine(http, () => "test-key");

        await engine.TranscribeAsync(new byte[320], Options(server.BaseUrl));

        server.BatchForm["model_id"].ShouldBe(["scribe_v2"]);
        server.BatchForm["no_verbatim"].ShouldBe(["true"]);
        server.BatchForm["keyterms"].ShouldBe(["Aspire", "Shouldly"]);
        server.BatchForm.ShouldNotContainKey("language_code");
    }

    [Fact]
    public async Task Sends_the_language_code_when_one_is_picked()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        using var http = new HttpClient();
        await using var engine = new ElevenLabsBatchSttEngine(http, () => "test-key");

        await engine.TranscribeAsync(new byte[320], Options(server.BaseUrl) with { LanguageCode = "de" });

        server.BatchForm["language_code"].ShouldBe(["de"]);
    }

    [Fact]
    public async Task Can_pack_keyterms_into_a_json_array_as_an_escape_hatch()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        using var http = new HttpClient();
        await using var engine = new ElevenLabsBatchSttEngine(http, () => "test-key");

        var options = Options(server.BaseUrl) with { KeytermsEncoding = "json" };
        await engine.TranscribeAsync(new byte[320], options);

        server.BatchForm["keyterms"].ShouldBe(["""["Aspire","Shouldly"]"""]);
    }

    [Fact]
    public async Task A_keyterm_the_api_would_reject_never_reaches_the_wire()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        using var http = new HttpClient();
        await using var engine = new ElevenLabsBatchSttEngine(http, () => "test-key");

        var options = Options(server.BaseUrl) with { Keyterms = ["Aspire", "wrapped [in] brackets"] };
        await engine.TranscribeAsync(new byte[320], options);

        server.BatchForm["keyterms"].ShouldBe(["Aspire"]);
    }

    [Fact]
    public async Task A_server_error_surfaces_with_the_response_body()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        server.BatchStatusCode = 401;
        server.BatchResponse = """{"detail":"invalid api key"}""";

        using var http = new HttpClient();
        await using var engine = new ElevenLabsBatchSttEngine(http, () => "bad-key");

        var exception = await Should.ThrowAsync<HttpRequestException>(
            () => engine.TranscribeAsync(new byte[320], Options(server.BaseUrl)));

        exception.Message.ShouldContain("401");
        exception.Message.ShouldContain("invalid api key");
    }

    [Fact]
    public void A_long_recording_has_more_time()
    {
        ElevenLabsBatchSttEngine.TimeFor(0).ShouldBe(TimeSpan.FromMinutes(5));
        ElevenLabsBatchSttEngine.TimeFor(3600L * PcmFormat.BytesPerSecond).ShouldBeGreaterThan(TimeSpan.FromMinutes(30));
    }

    [Fact]
    public async Task A_full_session_emits_the_text_on_stop()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        using var http = new HttpClient();
        await using var engine = new ElevenLabsBatchSttEngine(http, () => "test-key");

        var committed = new List<string>();
        engine.SegmentCommitted += committed.Add;

        // The microphone is open before the session is.
        await engine.PushAudioAsync(new byte[1600]);
        await engine.StartAsync(Options(server.BaseUrl));
        await engine.PushAudioAsync(new byte[1600]);
        committed.ShouldBeEmpty();

        await engine.StopAsync();

        committed.ShouldBe(["hallo aus dem Test"]);
        server.UploadedWav.Length.ShouldBe(44 + 3200);
    }

    [Theory]
    [InlineData("""{"detail":{"status":"quota_exceeded","message":"This request exceeds your quota of 10000."}}""", "Your ElevenLabs credits are used up")]
    [InlineData("""{"detail":{"status":"other","message":"The model is asleep."}}""", "ElevenLabs speech-to-text failed (401): The model is asleep.")]
    [InlineData("""{"detail":"invalid api key"}""", "ElevenLabs speech-to-text failed (401): invalid api key")]
    [InlineData("""{"detail":[{"msg":"no"}]}""", """ElevenLabs speech-to-text failed (401): {"detail":[{"msg":"no"}]}""")]
    [InlineData("<html>Bad gateway</html>", "ElevenLabs speech-to-text failed (401): <html>Bad gateway</html>")]
    public void A_refusal_is_a_sentence_where_there_is_one(string body, string expected) =>
        ElevenLabsError.FromResponse(401, body).ShouldBe(expected);

    [Theory]
    [InlineData("quota_exceeded", "Your ElevenLabs credits are used up")]
    [InlineData("rate_limited", "ElevenLabs realtime error (rate_limited): no")]
    public void So_is_one_in_a_session(string type, string expected) =>
        ElevenLabsError.FromSession(type, "no").ShouldBe(expected);
}

public class RealtimeSttProtocolTests
{
    private static SttSessionOptions Options(string baseUrl) => new()
    {
        ModelId = "scribe_v2_realtime",
        BaseUrl = baseUrl,
        Keyterms = ["Aspire"],
        NoVerbatim = true,
        VadSilenceThresholdSecs = 0.8,
    };

    [Fact]
    public async Task Stopped_while_connecting_it_hangs_up()
    {
        // A server that takes the call and says nothing yet. The connection used to come up after the stop
        // and stay open, with nobody left who knew about it.
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key");
        var token = TestContext.Current.CancellationToken;

        var starting = engine.StartAsync(Options($"http://127.0.0.1:{port}"), token);
        using var call = await listener.AcceptTcpClientAsync(token);

        // Not before the request is here. A line on which nothing was asked yet is kept by .NET for a while, and
        // is no session.
        var buffer = new byte[4096];
        (await call.GetStream().ReadAsync(buffer, token)).ShouldBeGreaterThan(0);
        await engine.StopAsync(token);

        await Should.ThrowAsync<OperationCanceledException>(() => starting.WaitAsync(TimeSpan.FromSeconds(5), token));
        try
        {
            while (await call.GetStream().ReadAsync(buffer, token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), token) > 0)
            {
                // The rest of the request. What counts is that the line is dead after it.
            }
        }
        catch (IOException)
        {
            // Reset instead of closed is just as dead.
        }
    }

    [Fact]
    public async Task Connects_with_the_key_and_the_session_parameters()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key");

        await engine.StartAsync(Options(server.BaseUrl));
        await engine.PushAudioAsync(new byte[3200]);
        await engine.StopAsync();

        server.ApiKeyHeader.ShouldBe("test-key");
        var query = Uri.UnescapeDataString(server.RealtimeQuery!);
        query.ShouldContain("model_id=scribe_v2_realtime");
        query.ShouldContain("audio_format=pcm_16000");
        query.ShouldContain("no_verbatim=true");
        query.ShouldContain("keyterms=Aspire");
        query.ShouldNotContain("[");
        query.ShouldNotContain("language_code");
    }

    [Fact]
    public async Task Streams_audio_in_100_ms_chunks()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key");

        await engine.StartAsync(Options(server.BaseUrl));
        await engine.PushAudioAsync(new byte[8000]); // 2.5 chunks
        await engine.StopAsync();

        var chunks = server.RealtimeMessages
            .Where(m => m.GetProperty("message_type").GetString() == "input_audio_chunk")
            .ToList();

        chunks.Count.ShouldBe(3); // two full chunks plus the tail flushed on stop
        Convert.FromBase64String(chunks[0].GetProperty("audio_base_64").GetString()!).Length.ShouldBe(3200);
        chunks[0].GetProperty("sample_rate").GetInt32().ShouldBe(PcmFormat.SampleRate);
        chunks[0].GetProperty("commit").GetBoolean().ShouldBeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8000)] // said while connecting
    public async Task The_library_goes_with_the_first_chunk_and_no_other(int before)
    {
        var terms = Enumerable.Range(1, 3000).Select(i => $"W\u00F6rtchen {i}").ToList();
        await using var server = await FakeElevenLabsServer.StartAsync();
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key");

        await engine.PushAudioAsync(new byte[before]);
        await engine.StartAsync(Options(server.BaseUrl) with { ModelId = "scribe_v3_live", Keyterms = terms });
        await engine.PushAudioAsync(new byte[8000]);
        await engine.StopAsync();

        var inTheAddress = server.RealtimeQuery!.Split("&keyterms=").Length - 1;
        server.RealtimeMessages[0].GetProperty("keyterm_library").EnumerateArray().Select(term => term.GetString())
            .ShouldBe(terms.Skip(inTheAddress));
        inTheAddress.ShouldBeGreaterThan(50);
        server.RealtimeMessages.Count.ShouldBeGreaterThan(2);
        server.RealtimeMessages.Skip(1).ShouldAllBe(message => !HasLibrary(message));
    }

    [Fact]
    public async Task So_it_does_in_a_take_that_is_nothing_but_its_end()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key");

        await engine.StartAsync(Options(server.BaseUrl) with { ModelId = "scribe_v3_live", Keyterms = [.. Enumerable.Range(1, 101).Select(i => $"T{i}")] });
        await engine.PushAudioAsync(new byte[1000]);
        await engine.StopAsync();

        server.RealtimeMessages.ShouldHaveSingleItem().GetProperty("keyterm_library").EnumerateArray().ShouldHaveSingleItem().GetString().ShouldBe("T101");
    }

    [Fact]
    public async Task Without_one_it_is_not_even_mentioned()
    {
        // Null is not nothing to somebody who checks what he gets.
        await using var server = await FakeElevenLabsServer.StartAsync();
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key");

        await engine.StartAsync(Options(server.BaseUrl) with { ModelId = "scribe_v3_live" });
        await engine.PushAudioAsync(new byte[3200]);
        await engine.StopAsync();

        server.RealtimeMessages.ShouldNotBeEmpty();
        server.RealtimeMessages.ShouldAllBe(message => !HasLibrary(message));
    }

    [Fact]
    public void An_umlaut_is_not_six_characters()
    {
        // A library of ten thousand terms goes out with every take.
        var words = System.Text.Encoding.UTF8.GetString(ElevenLabsRealtimeSttEngine.Chunk([], commit: false, ["\u00DCberpr\u00FCfung"]));

        words.ShouldContain("\"\u00DCberpr\u00FCfung\"");
    }

    private static bool HasLibrary(JsonElement message) => message.TryGetProperty("keyterm_library", out _);

    [Fact]
    public async Task What_was_said_while_connecting_goes_first()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key");

        await engine.PushAudioAsync(Enumerable.Repeat((byte)1, 5000).ToArray());
        await engine.StartAsync(Options(server.BaseUrl));
        await engine.PushAudioAsync(Enumerable.Repeat((byte)2, 3000).ToArray());
        await engine.StopAsync();

        server.RealtimeMessages
            .SelectMany(m => Convert.FromBase64String(m.GetProperty("audio_base_64").GetString()!))
            .ShouldBe([.. Enumerable.Repeat((byte)1, 5000), .. Enumerable.Repeat((byte)2, 3000)]);
    }

    [Fact]
    public async Task Stopped_right_after_connecting_nothing_of_it_is_missing()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key");

        await engine.PushAudioAsync(new byte[8000]);
        await engine.StartAsync(Options(server.BaseUrl));
        await engine.StopAsync();

        server.RealtimeMessages.Sum(m => Convert.FromBase64String(m.GetProperty("audio_base_64").GetString()!).Length).ShouldBe(8000);
        server.RealtimeMessages.Count(m => m.GetProperty("commit").GetBoolean()).ShouldBe(1);
    }

    [Fact]
    public async Task A_line_that_has_stalled_does_not_hold_the_stop()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        server.Stalls = true;
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key") { SendWithin = TimeSpan.FromMilliseconds(300) };
        var failed = new List<string>();
        engine.Failed += ex => failed.Add(ex.Message);
        var token = TestContext.Current.CancellationToken;

        // More than the network takes in on its own, so that the send hangs and keeps the line to itself.
        await engine.StartAsync(Options(server.BaseUrl), token);
        _ = engine.PushAudioAsync(new byte[30_000_000], token);
        await engine.StopAsync(token).WaitAsync(TimeSpan.FromSeconds(10), token);

        failed.ShouldHaveSingleItem().ShouldBe("The last words did not arrive");
    }

    [Fact]
    public async Task A_line_that_is_dead_is_noticed_during_the_take()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        server.Stalls = true;
        await using var engine = new ElevenLabsRealtimeSttEngine(
            () => "test-key", () => ElevenLabsRealtimeSttEngine.CreateSocket(TimeSpan.FromMilliseconds(100)));
        var failed = new TaskCompletionSource<Exception>();
        engine.Failed += ex => failed.TrySetResult(ex);
        var token = TestContext.Current.CancellationToken;

        await engine.StartAsync(Options(server.BaseUrl), token);
        (await failed.Task.WaitAsync(TimeSpan.FromSeconds(10), token)).Message.ShouldBe("The connection to ElevenLabs is gone");
    }

    [Fact]
    public async Task Commits_the_tail_when_the_recording_stops()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key");

        await engine.StartAsync(Options(server.BaseUrl));
        await engine.PushAudioAsync(new byte[3200]);
        await engine.StopAsync();

        var last = server.RealtimeMessages[^1];
        last.GetProperty("message_type").GetString().ShouldBe("input_audio_chunk");
        last.GetProperty("commit").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Raises_partials_and_committed_segments_separately()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key");

        var partials = new List<string>();
        var committed = new List<string>();
        engine.PartialTranscript += partials.Add;
        engine.SegmentCommitted += committed.Add;

        await engine.StartAsync(Options(server.BaseUrl));
        await engine.PushAudioAsync(new byte[3200]);
        await engine.StopAsync();

        partials.ShouldBe(["halb"]);
        committed.ShouldBe(["fertiger Satz"]);
    }

    [Fact]
    public async Task Surfaces_a_server_error_message()
    {
        await using var server = await FakeElevenLabsServer.StartAsync();
        server.RealtimeReplies = ["""{"message_type":"auth_error","error":"invalid api key"}"""];

        await using var engine = new ElevenLabsRealtimeSttEngine(() => "bad-key");
        var failures = new List<Exception>();
        engine.Failed += failures.Add;

        await engine.StartAsync(Options(server.BaseUrl));
        await engine.PushAudioAsync(new byte[3200]);
        await engine.StopAsync();

        failures.ShouldNotBeEmpty();
        failures[0].Message.ShouldContain("invalid api key");
    }

    private static string Committed(string text) => $$"""{"message_type":"committed_transcript","text":"{{text}}"}""";

    [Theory]
    // A pause just before the stop: the server commits on its own, and what came after it is the answer to the stop.
    [InlineData("vor der Pause", "und danach")]
    [InlineData("vor der Pause", "")]
    // It had committed before the stop, and nothing was said since.
    [InlineData("")]
    public async Task It_listens_until_the_stop_itself_is_answered_and_no_longer(params string[] replies)
    {
        var token = TestContext.Current.CancellationToken;
        await using var server = await FakeElevenLabsServer.StartAsync();
        server.RealtimeReplies = [];
        server.CommitReplies = [.. replies.Select(Committed)];
        // Far longer than the test may take: it has to know that it is done, not to give up.
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key") { ListenFor = TimeSpan.FromMinutes(1) };
        var committed = new List<string>();
        engine.SegmentCommitted += committed.Add;

        await engine.StartAsync(Options(server.BaseUrl), token);
        await engine.PushAudioAsync(new byte[3200], token);
        await engine.StopAsync(token).WaitAsync(TimeSpan.FromSeconds(10), token);

        committed.ShouldBe(replies.Where(reply => reply.Length > 0));
    }

    [Fact]
    public async Task What_was_said_after_a_pause_is_heard_with_the_waits_it_ships_with()
    {
        var token = TestContext.Current.CancellationToken;
        await using var server = await FakeElevenLabsServer.StartAsync();
        server.RealtimeReplies = [];
        server.CommitReplies = [Committed("vor der Pause"), Committed("und danach")];
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key");
        var committed = new List<string>();
        engine.SegmentCommitted += committed.Add;

        await engine.StartAsync(Options(server.BaseUrl), token);
        await engine.PushAudioAsync(new byte[3200], token);
        await engine.StopAsync(token);

        committed.ShouldBe(["vor der Pause", "und danach"]);
    }

    private static string Partial(string text) => $$"""{"message_type":"partial_transcript","text":"{{text}}"}""";

    /// <summary>
    /// Ten seconds of connecting hold several sentences, and the server answers with one segment for each. The
    /// second one was taken for the last, and the rest was gone without a word.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Everything_that_was_said_while_connecting_is_waited_for(bool isBehind, bool alreadySent)
    {
        var token = TestContext.Current.CancellationToken;
        await using var server = await FakeElevenLabsServer.StartAsync();
        server.RealtimeReplies = [];
        server.CommitReplies = [Committed("Eins."), Committed("Zwei."), Partial("Dr"), Partial("Drei"), Partial("Drei."), Committed("Drei."), Committed("Vier.")];
        server.CommitPause = TimeSpan.FromMilliseconds(120);

        // Nothing has piled up that this side knows of, but the answer is late.
        server.ThinksFor = TimeSpan.FromMilliseconds(isBehind ? 0 : 700);
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key") 
        {
            QuietMeansDone = TimeSpan.FromMilliseconds(isBehind ? 350 : 1),
            QuietAfterALateAnswer = TimeSpan.FromMilliseconds(isBehind ? 1 : 350),
        };
        var committed = new List<string>();
        engine.SegmentCommitted += committed.Add;

        await engine.PushAudioAsync(new byte[isBehind ? 2 * PcmFormat.BytesPerSecond : 3200], token);
        await engine.StartAsync(Options(server.BaseUrl), token);
        if (alreadySent)
            await engine.PushAudioAsync(new byte[3200], token);
        await engine.StopAsync(token).WaitAsync(TimeSpan.FromSeconds(10), token);

        committed.ShouldBe(["Eins.", "Zwei.", "Drei.", "Vier."]);
    }

    [Fact]
    public async Task A_server_that_never_gets_done_does_not_hold_the_stop()
    {
        var token = TestContext.Current.CancellationToken;
        await using var server = await FakeElevenLabsServer.StartAsync();
        server.RealtimeReplies = [];
        server.CommitReplies = [Committed("Eins."), .. Enumerable.Repeat(Partial("Und"), 200)];
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key") { ListenAtMost = TimeSpan.FromMilliseconds(200) };
        var failures = new List<string>();
        engine.Failed += ex => failures.Add(ex.Message);

        await engine.PushAudioAsync(new byte[2 * PcmFormat.BytesPerSecond], token);
        await engine.StartAsync(Options(server.BaseUrl), token);
        await engine.StopAsync(token).WaitAsync(TimeSpan.FromSeconds(1.5), token);
        failures.ShouldHaveSingleItem().ShouldBe("The last words did not arrive");
    }

    [Fact]
    public void What_comes_before_the_commit_does_not_answer_it()
    {
        var last = new ElevenLabsRealtimeSttEngine.LastWords(false, TimeSpan.FromMinutes(1));
        last.Heard("Noch von vorher.");
        last.First.IsCompleted.ShouldBeFalse();

        last.AreAskedFor();
        last.Heard("Die Antwort.");
        last.First.IsCompleted.ShouldBeTrue();
        last.All.IsCompleted.ShouldBeFalse();
        last.Heard(string.Empty);
        last.All.IsCompleted.ShouldBeTrue();
    }

    [Fact]
    public async Task And_no_longer_than_it_took_to_say_it()
    {
        var token = TestContext.Current.CancellationToken;
        await using var server = await FakeElevenLabsServer.StartAsync();
        server.RealtimeReplies = [];
        server.CommitReplies = [Committed("vor der Pause"), Committed("und danach")];
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key") { QuietMeansDone = TimeSpan.FromMinutes(1) };

        await engine.PushAudioAsync(new byte[PcmFormat.BytesPerSecond], token);
        await engine.StartAsync(Options(server.BaseUrl), token);
        await engine.PushAudioAsync(new byte[3200], token);
        await Task.Delay(1100, token);
        await engine.StopAsync(token).WaitAsync(TimeSpan.FromSeconds(10), token);
    }

    [Theory]
    [InlineData(false, "The last words did not arrive")]
    [InlineData(true, "ElevenLabs ended the session")]
    public async Task A_take_without_its_end_has_failed(bool ends, string message)
    {
        var token = TestContext.Current.CancellationToken;
        await using var server = await FakeElevenLabsServer.StartAsync();
        server.RealtimeReplies = [];
        server.CommitReplies = [];
        server.EndsAtCommit = ends;
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key");
        // Only where nothing comes at all may it be this wait that ends it.
        engine.AnswerWithin = ends ? TimeSpan.FromMinutes(1) : TimeSpan.FromMilliseconds(100);
        var failures = new List<Exception>();
        engine.Failed += failures.Add;

        await engine.StartAsync(Options(server.BaseUrl), token);
        await engine.PushAudioAsync(new byte[3200], token);
        await engine.StopAsync(token).WaitAsync(TimeSpan.FromSeconds(10), token);

        failures.ShouldHaveSingleItem().Message.ShouldBe(message);
    }

    [Theory]
    [InlineData(false, "Alles da.")]
    [InlineData(true, "Alles da.", "")]
    public async Task A_server_that_hangs_up_when_all_is_said_has_not_failed(bool beforeTheGoodbye, params string[] replies)
    {
        var token = TestContext.Current.CancellationToken;
        await using var server = await FakeElevenLabsServer.StartAsync();
        server.RealtimeReplies = [];
        server.CommitReplies = [.. replies.Select(Committed)];
        server.HangsUp = !beforeTheGoodbye;
        server.EndsAtCommit = beforeTheGoodbye;
        await using var engine = new ElevenLabsRealtimeSttEngine(() => "test-key");
        var committed = new List<string>();
        var failures = new List<Exception>();
        engine.SegmentCommitted += committed.Add;
        engine.Failed += failures.Add;

        await engine.StartAsync(Options(server.BaseUrl), token);
        await engine.PushAudioAsync(new byte[3200], token);
        await engine.StopAsync(token);

        committed.ShouldBe(["Alles da."]);
        failures.ShouldBeEmpty();
    }
}
