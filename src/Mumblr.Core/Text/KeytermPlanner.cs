namespace Mumblr.Core.Text;

/// <summary>Keyterm limits per backend, and per billing rule. Batch allows far more terms than realtime.</summary>
public readonly record struct KeytermLimits(int MaxTerms, int MaxTermLength, int MaxTotalLength = int.MaxValue)
{
    public static readonly KeytermLimits Batch = new(1000, 50);

    /// <summary>
    /// Tried against both realtime models in December 2026: 101 terms are refused, and so are more than
    /// 1000 characters over all of them.
    /// </summary>
    public static readonly KeytermLimits Realtime = new(100, 50, 1000);

    /// <summary>
    /// A command is a few seconds of speech, and more than 100 keyterms bill every batch request
    /// as at least 20 seconds. The head of the list is what a command names most often anyway.
    /// </summary>
    public static readonly KeytermLimits CommandClip = Batch with { MaxTerms = 100 };

    /// <summary>
    /// What fits beside the keyterms of a realtime session. Tried on 1 January 2027: one term more, or one
    /// character, and the session is over. There is a limit of 2 MB as well, which these two cannot reach.
    /// </summary>
    public static readonly KeytermLimits Library = new(10_000, 50);
}

/// <summary>
/// The two ways a term gets into a realtime session: the model expects the keyterms all the time, and looks into the
/// library when it hears something like one of them.
/// </summary>
public sealed record RealtimeKeyterms(IReadOnlyList<string> Keyterms, IReadOnlyList<string> Library);

/// <summary>
/// Trims a user maintained, priority ordered keyterm list down to what a backend accepts.
/// Order is the priority: the head of the list survives.
/// </summary>
public static class KeytermPlanner
{
    /// <summary>
    /// ElevenLabs rejects the whole request - not just the offending term - if any keyterm carries
    /// one of these. Verified against a live 400: "Some keyword contains invalid characters".
    /// </summary>
    public static readonly char[] ForbiddenCharacters = ['<', '>', '{', '}', '[', ']', '\\'];

    /// <summary>A keyterm may hold at most this many words after normalisation.</summary>
    public const int MaxWords = 5;

    public static IReadOnlyList<string> Plan(IEnumerable<string> keyterms, KeytermLimits limits)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        var total = 0;

        foreach (var raw in keyterms)
        {
            var term = raw?.Trim();
            if (string.IsNullOrEmpty(term) || term.Length > limits.MaxTermLength)
                continue;
            if (!IsAcceptable(term))
                continue;
            // Skipped, not the end of it: a shorter one further down still fits.
            if (total + term.Length > limits.MaxTotalLength)
                continue;
            if (!seen.Add(term))
                continue;

            result.Add(term);
            total += term.Length;
            if (result.Count == limits.MaxTerms)
                break;
        }

        return result;
    }

    /// <summary>The head of the list as keyterms, and what does not fit there into the library.</summary>
    public static RealtimeKeyterms PlanRealtime(IEnumerable<string> keyterms, string modelId)
    {
        var terms = keyterms.ToList();
        var head = Plan(terms, KeytermLimits.Realtime);
        if (!HasLibrary(modelId))
            return new(head, []);

        var rest = Plan(terms, KeytermLimits.Library with { MaxTerms = int.MaxValue })
            .Except(head, StringComparer.OrdinalIgnoreCase)
            .Take(KeytermLimits.Library.MaxTerms);
        return new(head, [.. rest]);
    }

    /// <summary>By name and not by exclusion: a model without one ends the session over it, and with it the text of the take.</summary>
    private static bool HasLibrary(string modelId) => modelId.Equals("scribe_v3_live", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A term the API would reject is dropped rather than repaired. Truncating or stripping
    /// characters would silently bias the transcript towards a word the user never asked for,
    /// and one bad term otherwise costs the entire recording.
    /// </summary>
    public static bool IsAcceptable(string term) =>
        term.IndexOfAny(ForbiddenCharacters) < 0 &&
        term.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length <= MaxWords;
}
