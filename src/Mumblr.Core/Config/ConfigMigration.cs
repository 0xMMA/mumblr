using System.Security.Cryptography;
using System.Text;

namespace Mumblr.Core.Config;

/// <summary>
/// Brings a loaded config up to the current shipped defaults.
///
/// The file is written in full on first run, defaults included, so every install carries a copy
/// of whatever prompt shipped at the time - and keeps it through every update. A stored value
/// that still equals an older shipped default was never edited and follows the current default.
/// Anything else is the user's and stays.
///
/// When a shipped default changes, add the fingerprint of the text it replaces here in the same
/// commit, or no existing install ever sees the new one. <see cref="Fingerprint(string)"/> is how
/// you compute it, and every entry is pinned against its literal text in the tests - a wrong
/// fingerprint is otherwise silent. Layout is ignored, so the indentation of a raw string literal
/// does not matter.
/// </summary>
public static class ConfigMigration
{
    /// <summary>Header prompts that shipped before the current one, oldest first. Unreleased ones too - a dev box runs those.</summary>
    private static readonly HashSet<string> LegacyHeaderPrompts =
    [
        "739f135f7fd0565f41286a1059ad25e12f584e36d7f329a8bfa080013feea16b", // 0.1.0-0.1.4 "You are a prompt assistant for dictated text."
        "261ddd57fb11286ba823ffd222bcaa55f7ba577de6241521844539e257ca1718", // 0.1.5 "mumblr, a voice recorder, is calling you"
        "f86effd995a7d95dffc8645418d589bc0e1ff0e72add2990060d8fa65ff0548a", // 0.1.6 "The file holds dictated German"
        "84a8df986008a764277ff623513586392dd0b0967753594b9d9b15f247bac245", // unreleased, between 0.1.6 and 0.2.0: language rule without the translation clause
        "bb4405600efa4e384e6ca0a75d26f6a3383a51ae26b74a6b5a171bf3cf59b878", // 0.2.0-0.3.0 summary pinned to English
        "6180570108ed9c1bf31c20aa3c59631ac91f1f56727cdbdcbbddbc95cc2e3183", // 0.3.1 file not yet called a transcript
    ];

    /// <summary>Brings an older file up to date. True when anything changed.</summary>
    public static bool Apply(MumblrConfig config)
    {
        var changed = false;

        if (LegacyHeaderPrompts.Contains(Fingerprint(config.Claude.HeaderPrompt)))
        {
            config.Claude.HeaderPrompt = ClaudeConfig.DefaultHeaderPrompt;
            changed = true;
        }

        return MoveModels(config.Stt) || changed;
    }

    /// <summary>
    /// The model keys carried the shipped default in every file. That one is dropped, so the current
    /// default applies; anything else was typed in and moves to the key that says so.
    /// </summary>
    private static bool MoveModels(SttConfig stt)
    {
        if (stt.BatchModelId is null && stt.RealtimeModelId is null)
            return false;

        if (stt.BatchModelId is { } batch && batch.Trim() != "scribe_v2")
            stt.BatchModel ??= batch;
        if (stt.RealtimeModelId is { } realtime && realtime.Trim() != "scribe_v2_realtime")
            stt.RealtimeModel ??= realtime;

        stt.BatchModelId = null;
        stt.RealtimeModelId = null;
        return true;
    }

    /// <summary>How a new legacy entry above is computed. Layout-insensitive; see the tests.</summary>
    public static string Fingerprint(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(text))));

    private static string Normalize(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
