using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Data.Converters;

namespace Mumblr.App.ViewModels;

/// <summary>Small value converters used by the main window.</summary>
public static class Converters
{
    /// <summary>
    /// A language code as a word. The config holds what ElevenLabs takes; a picker reading "de" next
    /// to one reading "Realtime" is the config showing through.
    /// </summary>
    public static readonly IValueConverter LanguageName = new FuncValueConverter<string?, string>(NameOf);

    /// <summary>
    /// Windows names an endpoint "Microphone (NVIDIA Broadcast)". In a narrow toolbar the first word
    /// is the one that gets to stay, and it is the one that says nothing. The open list has room for
    /// the whole name, where a headset's two endpoints need telling apart.
    /// </summary>
    public static readonly IValueConverter ShortDeviceName = new FuncValueConverter<string?, string>(ShortNameOf);

    internal static string ShortNameOf(string? device)
    {
        var name = device?.Trim() ?? string.Empty;
        var open = name.IndexOf('(');

        return open > 0 && name.EndsWith(')') && name.Length - open > 2 ? name[(open + 1)..^1].Trim() : name;
    }

    internal static string NameOf(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return string.Empty;

        if (string.Equals(code, MainViewModel.AutoLanguage, StringComparison.OrdinalIgnoreCase))
            return "Any language";

        return Names.GetValueOrDefault(code.Trim(), code);
    }

    /// <summary>Every code there is a name for, in the order of the names.</summary>
    internal static IReadOnlyList<string> LanguageCodes => [.. Names.OrderBy(name => name.Value, StringComparer.Ordinal).Select(name => name.Key)];

    /// <summary>
    /// Spelled out because the app is built culture-invariant, where .NET answers "de" with "de".
    /// The languages Scribe does well; any other code is shown as the code it is.
    /// </summary>
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ar"] = "Arabic", ["bg"] = "Bulgarian", ["bs"] = "Bosnian", ["ca"] = "Catalan", ["cs"] = "Czech",
        ["da"] = "Danish", ["de"] = "German", ["el"] = "Greek", ["en"] = "English", ["es"] = "Spanish",
        ["et"] = "Estonian", ["fi"] = "Finnish", ["fr"] = "French", ["he"] = "Hebrew", ["hi"] = "Hindi",
        ["hr"] = "Croatian", ["hu"] = "Hungarian", ["id"] = "Indonesian", ["is"] = "Icelandic", ["it"] = "Italian",
        ["ja"] = "Japanese", ["ko"] = "Korean", ["lt"] = "Lithuanian", ["lv"] = "Latvian", ["mk"] = "Macedonian",
        ["ms"] = "Malay", ["nl"] = "Dutch", ["no"] = "Norwegian", ["pl"] = "Polish", ["pt"] = "Portuguese",
        ["ro"] = "Romanian", ["ru"] = "Russian", ["sk"] = "Slovak", ["sl"] = "Slovenian", ["sr"] = "Serbian",
        ["sv"] = "Swedish", ["ta"] = "Tamil", ["th"] = "Thai", ["tr"] = "Turkish", ["uk"] = "Ukrainian",
        ["ur"] = "Urdu", ["vi"] = "Vietnamese", ["zh"] = "Chinese",
    };
}
