using Mumblr.Core.Config;
using Mumblr.Core.Stt;

namespace Mumblr.Core.Tests;

public class SttSessionOptionsFactoryTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("auto")]
    [InlineData("AUTO")]
    public void Auto_and_blank_language_codes_are_not_sent(string? code)
    {
        // "auto" is a picker value, never a language code; a hand-written one must not reach the wire.
        var config = new MumblrConfig();
        config.Stt.LanguageCode = code;

        SttSessionOptionsFactory.ForRecording(config, SttMode.Realtime).LanguageCode.ShouldBeNull();
        SttSessionOptionsFactory.ForCommandClip(config).LanguageCode.ShouldBeNull();
    }

    [Fact]
    public void A_padded_language_code_is_trimmed()
    {
        var config = new MumblrConfig();
        config.Stt.LanguageCode = " de ";

        SttSessionOptionsFactory.ForRecording(config, SttMode.Batch).LanguageCode.ShouldBe("de");
    }

    [Fact]
    public void A_picked_language_keeps_the_rest_of_the_list_as_secondary()
    {
        var config = new MumblrConfig();
        config.Stt.Languages = ["de", "en", "fr"];
        config.Stt.LanguageCode = "de";

        SttSessionOptionsFactory.ForRecording(config, SttMode.Realtime).SecondaryLanguages.ShouldBe(["en", "fr"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("auto")]
    public void Auto_stays_open_to_every_language(string? code)
    {
        // The list is a shipped default nobody may have looked at; auto must not narrow to it.
        var config = new MumblrConfig();
        config.Stt.Languages = ["de", "en"];
        config.Stt.LanguageCode = code;

        SttSessionOptionsFactory.ForRecording(config, SttMode.Realtime).SecondaryLanguages.ShouldBeEmpty();
    }

    [Fact]
    public void Secondary_languages_skip_blanks_auto_duplicates_and_the_primary()
    {
        var config = new MumblrConfig();
        config.Stt.Languages = [" en ", "", "auto", "EN", "De", "fr"];
        config.Stt.LanguageCode = "de";

        SttSessionOptionsFactory.ForRecording(config, SttMode.Realtime).SecondaryLanguages.ShouldBe(["en", "fr"]);
    }

    [Fact]
    public void The_command_clip_sends_at_most_100_keyterms_and_keeps_the_head_of_the_list()
    {
        // Over 100 keyterms bills a few seconds of command as 20.
        var config = new MumblrConfig { Keyterms = [.. Enumerable.Range(0, 300).Select(i => $"term{i}")] };

        var keyterms = SttSessionOptionsFactory.ForCommandClip(config).Keyterms;

        keyterms.Count.ShouldBe(100);
        keyterms[0].ShouldBe("term0");
        keyterms[^1].ShouldBe("term99");
    }

    [Fact]
    public void A_rejected_term_does_not_cost_the_command_clip_a_slot()
    {
        var config = new MumblrConfig { Keyterms = ["bad<term", .. Enumerable.Range(0, 150).Select(i => $"term{i}")] };

        var keyterms = SttSessionOptionsFactory.ForCommandClip(config).Keyterms;

        keyterms.Count.ShouldBe(100);
        keyterms[0].ShouldBe("term0");
    }

    [Fact]
    public void The_dictation_still_gets_the_whole_keyterm_list()
    {
        var config = new MumblrConfig { Keyterms = [.. Enumerable.Range(0, 300).Select(i => $"term{i}")] };

        SttSessionOptionsFactory.ForRecording(config, SttMode.Batch).Keyterms.Count.ShouldBe(300);
    }
}

public class RealtimeUriTests
{
    private static SttSessionOptions Options(params string[] keyterms) => new()
    {
        ModelId = "scribe_v2_realtime",
        Keyterms = keyterms,
        NoVerbatim = true,
        VadSilenceThresholdSecs = 0.8,
    };

    [Fact]
    public void Builds_a_wss_url_for_the_realtime_endpoint()
    {
        var uri = ElevenLabsRequest.BuildRealtimeUri(Options(), []);

        uri.Scheme.ShouldBe("wss");
        uri.AbsolutePath.ShouldBe("/v1/speech-to-text/realtime");
        uri.Query.ShouldContain("model_id=scribe_v2_realtime");
        uri.Query.ShouldContain("audio_format=pcm_16000");
        uri.Query.ShouldContain("no_verbatim=true");
        uri.Query.ShouldContain("commit_strategy=vad");
    }

    [Fact]
    public void Omits_the_language_code_so_the_model_auto_detects()
    {
        var uri = ElevenLabsRequest.BuildRealtimeUri(Options(), []);

        uri.Query.ShouldNotContain("language_code");
    }

    [Fact]
    public void Sends_the_language_code_when_one_is_picked()
    {
        var uri = ElevenLabsRequest.BuildRealtimeUri(Options() with { LanguageCode = "de" }, []);

        uri.Query.ShouldContain("language_code=de");
    }

    [Fact]
    public void Sends_secondary_languages_as_repeated_parameters()
    {
        var uri = ElevenLabsRequest.BuildRealtimeUri(Options() with { LanguageCode = "de", SecondaryLanguages = ["en", "fr"] }, []);

        uri.Query.ShouldContain("secondary_languages=en&secondary_languages=fr");
    }

    [Fact]
    public void Omits_secondary_languages_when_there_are_none()
    {
        ElevenLabsRequest.BuildRealtimeUri(Options(), []).Query.ShouldNotContain("secondary_languages");
    }

    [Fact]
    public void Sends_keyterms_as_repeated_parameters_by_default()
    {
        var uri = ElevenLabsRequest.BuildRealtimeUri(Options(), ["Aspire", "Shouldly"]);

        uri.Query.ShouldContain("keyterms=Aspire");
        uri.Query.ShouldContain("keyterms=Shouldly");

        // A packed array reads as one 30+ character keyterm and the session is refused outright.
        Uri.UnescapeDataString(uri.Query).ShouldNotContain("[");
    }

    [Theory]
    [InlineData("repeated")]
    [InlineData("")]
    [InlineData("reapeated")]
    [InlineData("REPEATED")]
    public void Anything_but_an_explicit_json_opt_in_sends_repeated_parameters(string encoding)
    {
        // Fail safe, not fail open: a typo in the config must not silently reintroduce the
        // encoding that made every single request fail.
        var options = Options() with { KeytermsEncoding = encoding };

        var uri = ElevenLabsRequest.BuildRealtimeUri(options, ["Aspire", "Shouldly"]);

        uri.Query.ShouldContain("keyterms=Aspire");
        Uri.UnescapeDataString(uri.Query).ShouldNotContain("[");
    }

    [Fact]
    public void Can_pack_keyterms_into_a_json_array_as_an_escape_hatch()
    {
        var options = Options() with { KeytermsEncoding = "json" };

        var uri = ElevenLabsRequest.BuildRealtimeUri(options, ["Aspire", "Shouldly"]);

        Uri.UnescapeDataString(uri.Query).ShouldContain("""keyterms=["Aspire","Shouldly"]""");
    }

    [Fact]
    public void Uses_a_plain_ws_scheme_for_a_local_backend()
    {
        var options = Options() with { BaseUrl = "http://localhost:8080" };

        ElevenLabsRequest.BuildRealtimeUri(options, []).Scheme.ShouldBe("ws");
    }
}

public class ElevenLabsResponseTests
{
    [Fact]
    public void Reads_the_text_from_a_single_channel_response()
    {
        var body = """{"language_code":"deu","text":"Hallo Welt","words":[]}""";

        ElevenLabsBatchSttEngine.ExtractText(body).ShouldBe("Hallo Welt");
    }

    [Fact]
    public void Joins_multi_channel_transcripts()
    {
        var body = """{"transcripts":[{"text":"eins"},{"text":"zwei"}]}""";

        ElevenLabsBatchSttEngine.ExtractText(body).ShouldBe("eins zwei");
    }

    [Fact]
    public void Parses_a_partial_transcript_message()
    {
        var message = ElevenLabsRealtimeSttEngine.ParseMessage("""{"message_type":"partial_transcript","text":"halb"}""");

        message.Type.ShouldBe("partial_transcript");
        message.Text.ShouldBe("halb");
    }

    [Fact]
    public void Parses_a_committed_transcript_message()
    {
        var message = ElevenLabsRealtimeSttEngine.ParseMessage("""{"message_type":"committed_transcript","text":"fertig"}""");

        message.Type.ShouldBe("committed_transcript");
        message.Text.ShouldBe("fertig");
    }

    [Fact]
    public void Parses_an_error_message()
    {
        var message = ElevenLabsRealtimeSttEngine.ParseMessage("""{"message_type":"auth_error","error":"bad key"}""");

        message.Type.ShouldBe("auth_error");
        message.Error.ShouldBe("bad key");
    }
}

public class ApiKeyProviderTests
{
    [Fact]
    public void Prefers_the_elevenlabs_variable()
    {
        var key = ApiKeyProvider.TryGet(name => name == ApiKeyProvider.PrimaryVariable ? "primary" : "fallback");

        key.ShouldBe("primary");
    }

    [Fact]
    public void Falls_back_to_xi_api_key()
    {
        var key = ApiKeyProvider.TryGet(name => name == ApiKeyProvider.FallbackVariable ? "fallback" : null);

        key.ShouldBe("fallback");
    }

    [Fact]
    public void Throws_a_helpful_error_when_nothing_is_set()
    {
        var exception = Should.Throw<InvalidOperationException>(() => ApiKeyProvider.Require(_ => null));

        exception.Message.ShouldContain("ELEVENLABS_API_KEY");
    }
}
