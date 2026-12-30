namespace Mumblr.Core.Stt;

/// <summary>Everything a backend needs for one recording. The keyterm list arrives in priority order.</summary>
public sealed record SttSessionOptions
{
    public required string ModelId { get; init; }

    /// <summary>Priority ordered; each backend trims it to its own limit, the command clip to fewer still.</summary>
    public IReadOnlyList<string> Keyterms { get; init; } = [];

    public bool NoVerbatim { get; init; } = true;

    /// <summary>Null means auto-detect.</summary>
    public string? LanguageCode { get; init; }

    /// <summary>
    /// Other languages allowed besides a picked <see cref="LanguageCode"/>; empty on auto. Realtime
    /// only - batch has no such parameter and ignores them.
    /// </summary>
    public IReadOnlyList<string> SecondaryLanguages { get; init; } = [];

    public string BaseUrl { get; init; } = "https://api.elevenlabs.io";

    public double VadSilenceThresholdSecs { get; init; } = 0.8;

    /// <summary>
    /// "repeated" sends one entry per term, which is what both endpoints accept. "json" packs the
    /// list into a single value and is rejected - it exists only as an escape hatch if the API
    /// changes shape again.
    /// </summary>
    public string KeytermsEncoding { get; init; } = "repeated";
}
