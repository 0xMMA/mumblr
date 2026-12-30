using Mumblr.Core.Config;
using Mumblr.Core.Text;

namespace Mumblr.Core.Tests;

/// <summary>
/// What <see cref="ConfigStore.Load"/> makes of a file someone edited by hand or an older build
/// wrote. Two rules: a null means the default for that key and costs nothing else, and a stored
/// value that still equals an older shipped default follows the current one.
/// </summary>
public sealed class ConfigMigrationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"mumblr-migration-{Guid.NewGuid():N}");
    private readonly string path;

    public ConfigMigrationTests()
    {
        Directory.CreateDirectory(directory);
        path = Path.Combine(directory, "config.json");
    }

    private MumblrConfig Load(string json)
    {
        File.WriteAllText(path, json);
        return new ConfigStore(path).Load();
    }

    // ---------------------------------------------------------------- nulls

    [Theory]
    // Reference types.
    [InlineData("""{"claude":null}""")]
    [InlineData("""{"claude":{"headerPrompt":null}}""")]
    [InlineData("""{"prebuiltCommands":null}""")]
    [InlineData("""{"stt":{"languages":null},"keyterms":null,"dictionary":null,"hotkeys":null}""")]
    // Value types. These throw inside the deserializer, which used to cost the whole file.
    [InlineData("""{"sttMode":null}""")]
    [InlineData("""{"hotkeys":{"enabled":null}}""")]
    [InlineData("""{"stt":{"noVerbatim":null,"vadSilenceThresholdSecs":null}}""")]
    [InlineData("""{"claude":{"timeoutSeconds":null,"safeMode":null,"restricted":null,"useJsonSchema":null}}""")]
    public void A_hand_edited_null_means_the_default_and_keeps_every_other_setting(string json)
    {
        // "Settings file" in the menu invites hand editing, and "x": null is what an editor leaves behind.
        // Losing that one key to a default is fine; losing the file is not.
        var config = Load(json.Insert(1, "\"microphoneDeviceId\":\"dev-1\","));

        config.MicrophoneDeviceId.ShouldBe("dev-1");
        config.Claude.HeaderPrompt.ShouldBe(ClaudeConfig.DefaultHeaderPrompt);
        config.Stt.Languages.ShouldBe(["de", "en"]);
        config.Stt.NoVerbatim.ShouldBeTrue();
        config.Hotkeys.Enabled.ShouldBeTrue();
        config.Claude.TimeoutSeconds.ShouldBe(180);
        config.Keyterms.ShouldNotBeEmpty();
        config.Dictionary.ShouldNotBeEmpty();
    }

    [Fact]
    public void A_null_dictionary_replacement_is_dropped_rather_than_carried_into_the_recording()
    {
        // It survived the load and threw on the first committed segment - on the UI thread,
        // mid-recording, with no handler above it.
        var config = Load("""{"dictionary":{"clod code":null,"dotnet":".NET"}}""");

        new TextPostProcessor(config.Dictionary).Apply("clod code and dotnet").ShouldBe("clod code and .NET");
    }

    [Fact]
    public void A_config_that_is_not_json_at_all_still_starts_the_app()
    {
        Should.NotThrow(() => Load("{ this is not json"));
    }

    // ---------------------------------------------------------------- shipped defaults

    [Fact]
    public void A_header_prompt_that_is_an_older_shipped_default_becomes_the_current_one()
    {
        var prompt = System.Text.Json.JsonSerializer.Serialize(ShippedDefaults.OldestHeaderPrompt);
        var config = Load("{\"claude\":{\"headerPrompt\":" + prompt + "}}");

        config.Claude.HeaderPrompt.ShouldBe(ClaudeConfig.DefaultHeaderPrompt);
        // Written back, so the migration runs once, not on every start.
        File.ReadAllText(path).ShouldContain("language the file is in");
    }

    /// <summary>
    /// End to end, per shipped header: the pinned fingerprints below prove the hex matches the
    /// text, this proves the hex is the one in the set - a typo there fails nothing else.
    /// </summary>
    [Theory]
    [InlineData(ShippedDefaults.OldestHeaderPrompt)]
    [InlineData(ShippedDefaults.Header015)]
    [InlineData(ShippedDefaults.Header016)]
    [InlineData(ShippedDefaults.HeaderUnreleased)]
    [InlineData(ShippedDefaults.Header020)]
    [InlineData(ShippedDefaults.Header031)]
    public void Every_shipped_header_migrates_on_load(string shipped)
    {
        var prompt = System.Text.Json.JsonSerializer.Serialize(shipped);

        Load("{\"claude\":{\"headerPrompt\":" + prompt + "}}").Claude.HeaderPrompt.ShouldBe(ClaudeConfig.DefaultHeaderPrompt);
    }

    [Fact]
    public void An_edited_header_prompt_is_left_alone()
    {
        var config = Load("""{"claude":{"headerPrompt":"Be terse. Edit only the file named."}}""");

        config.Claude.HeaderPrompt.ShouldBe("Be terse. Edit only the file named.");
    }

    [Fact]
    public void A_model_that_was_only_the_shipped_default_makes_way_for_the_current_one()
    {
        var config = Load("""{"stt":{"batchModelId":"scribe_v2","realtimeModelId":"scribe_v2_realtime","languageCode":"de"}}""");

        config.Stt.ResolveBatchModel().ShouldBe(SttConfig.DefaultBatchModel);
        config.Stt.ResolveRealtimeModel().ShouldBe(SttConfig.DefaultRealtimeModel);
        config.Stt.LanguageCode.ShouldBe("de");

        // Gone from the file, so the default after this one needs no migration.
        File.ReadAllText(path).ShouldNotContain("odelId");
    }

    [Fact]
    public void A_model_somebody_typed_in_is_kept()
    {
        var config = Load("""{"stt":{"batchModelId":"scribe_v1","realtimeModelId":"scribe_v2_realtime"}}""");

        config.Stt.ResolveBatchModel().ShouldBe("scribe_v1");
        config.Stt.ResolveRealtimeModel().ShouldBe(SttConfig.DefaultRealtimeModel);

        // And the way back to the older one stays open.
        Load("""{"stt":{"realtimeModel":"scribe_v2_realtime"}}""").Stt.ResolveRealtimeModel().ShouldBe("scribe_v2_realtime");
    }

    [Fact]
    public void A_key_this_build_does_not_know_survives_a_save()
    {
        // The commands of an older config, a key a newer build wrote, a typo the user is about to
        // fix: a microphone pick rewrites the whole file and has no business deleting any of them.
        var config = Load("""{"prebuiltCommands":[{"label":"Shorter","text":"Halve it."}],"fromTheFuture":{"a":1}}""");
        config.MicrophoneDeviceId = "2";

        new ConfigStore(path).Save(config);

        var written = File.ReadAllText(path);
        written.ShouldContain("Halve it.");
        written.ShouldContain("fromTheFuture");
        written.ShouldContain("\"microphoneDeviceId\": \"2\"");
    }

    [Fact]
    public void The_current_defaults_are_not_migrated()
    {
        ConfigMigration.Apply(new MumblrConfig()).ShouldBeFalse();
    }

    // ---------------------------------------------------------------- fingerprints

    /// <summary>
    /// A fingerprint cannot be checked by eye, and a wrong one is silent: no install migrates and
    /// no other test fails. Each is pinned here against the literal text it stands for.
    /// </summary>
    [Theory]
    [InlineData("739f135f7fd0565f41286a1059ad25e12f584e36d7f329a8bfa080013feea16b", ShippedDefaults.OldestHeaderPrompt)]
    [InlineData("261ddd57fb11286ba823ffd222bcaa55f7ba577de6241521844539e257ca1718", ShippedDefaults.Header015)]
    [InlineData("f86effd995a7d95dffc8645418d589bc0e1ff0e72add2990060d8fa65ff0548a", ShippedDefaults.Header016)]
    [InlineData("84a8df986008a764277ff623513586392dd0b0967753594b9d9b15f247bac245", ShippedDefaults.HeaderUnreleased)]
    [InlineData("bb4405600efa4e384e6ca0a75d26f6a3383a51ae26b74a6b5a171bf3cf59b878", ShippedDefaults.Header020)]
    [InlineData("6180570108ed9c1bf31c20aa3c59631ac91f1f56727cdbdcbbddbc95cc2e3183", ShippedDefaults.Header031)]
    public void Every_legacy_header_fingerprint_matches_the_text_it_stands_for(string fingerprint, string text) =>
        ConfigMigration.Fingerprint(text).ShouldBe(fingerprint);

    /// <summary>Layout only, so the indentation of a raw string literal cannot change a fingerprint.</summary>
    [Fact]
    public void The_fingerprint_ignores_layout_but_not_words()
    {
        ConfigMigration.Fingerprint("  one\n\n  two  ").ShouldBe(ConfigMigration.Fingerprint("one two"));
        ConfigMigration.Fingerprint("one two").ShouldNotBe(ConfigMigration.Fingerprint("one twos"));
    }

    public void Dispose() => TestDirectories.Delete(directory);
}
