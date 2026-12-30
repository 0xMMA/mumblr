using System.Net.Http;
using Mumblr.Core.Config;
using Mumblr.Core.Text;

namespace Mumblr.Core.Stt;

/// <summary>Builds the ElevenLabs backends. Swapping in a local backend later means replacing this.</summary>
public sealed class ElevenLabsSttEngineFactory : ISttEngineFactory
{
    private readonly HttpClient http;

    public ElevenLabsSttEngineFactory(HttpClient http) => this.http = http;

    public ISttEngine Create(SttMode mode) => mode switch
    {
        SttMode.Realtime => new ElevenLabsRealtimeSttEngine(),
        _ => new ElevenLabsBatchSttEngine(http),
    };

    public IClipTranscriber CreateClipTranscriber() => new ElevenLabsBatchSttEngine(http);
}

/// <summary>Turns the config into the options one recording session runs with.</summary>
public static class SttSessionOptionsFactory
{
    public static SttSessionOptions ForRecording(MumblrConfig config, SttMode mode) => new()
    {
        ModelId = mode == SttMode.Realtime ? config.Stt.ResolveRealtimeModel() : config.Stt.ResolveBatchModel(),
        Keyterms = config.Keyterms,
        NoVerbatim = config.Stt.NoVerbatim,
        LanguageCode = LanguageOrNull(config.Stt.LanguageCode),
        SecondaryLanguages = SecondaryLanguages(config.Stt),
        BaseUrl = config.Stt.BaseUrl,
        VadSilenceThresholdSecs = config.Stt.VadSilenceThresholdSecs,
        KeytermsEncoding = config.Stt.KeytermsEncoding,
    };

    /// <summary>The command clip always goes through batch, whatever channel 1 is set to.</summary>
    public static SttSessionOptions ForCommandClip(MumblrConfig config) => new()
    {
        ModelId = config.Stt.ResolveBatchModel(),
        Keyterms = KeytermPlanner.Plan(config.Keyterms, KeytermLimits.CommandClip),
        NoVerbatim = true,
        LanguageCode = LanguageOrNull(config.Stt.LanguageCode),
        BaseUrl = config.Stt.BaseUrl,
        KeytermsEncoding = config.Stt.KeytermsEncoding,
    };

    /// <summary>
    /// Picking a language means "mostly this one", not "only this one": the rest of the picker list
    /// stays allowed. Auto sends none - the list ships as de/en in every config, and narrowing auto
    /// to it would hold anyone who never opened the file to two languages they may not speak.
    /// </summary>
    private static IReadOnlyList<string> SecondaryLanguages(SttConfig stt)
    {
        var primary = LanguageOrNull(stt.LanguageCode);
        if (primary is null)
            return [];

        return (stt.Languages ?? [])
            .Select(LanguageOrNull)
            .OfType<string>()
            .Where(code => !string.Equals(code, primary, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>"auto" is a picker value, never a language code; a hand-written one must not reach the wire.</summary>
    private static string? LanguageOrNull(string? code)
    {
        var trimmed = code?.Trim();
        return string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, "auto", StringComparison.OrdinalIgnoreCase)
            ? null
            : trimmed;
    }
}
