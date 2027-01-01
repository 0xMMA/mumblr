using Mumblr.Core.Config;
using Mumblr.Core.Text;

namespace Mumblr.Core.CommandLine;

/// <summary>
/// What `mumblr` does in a terminal without opening a window. Made for an agent that is told "if a name keeps coming
/// out wrong, write it down" and has nothing but a shell: it need not know where the settings are or what may be
/// in them.
/// </summary>
public static class MumblrCommand
{
    public const int Done = 0;
    public const int Refused = 1;
    public const int NotUnderstood = 2;

    /// <summary>Null when this is no command: a folder, or nothing, and a window is to open.</summary>
    public static int? Run(IReadOnlyList<string> args, ConfigStore store, string version, TextWriter output, TextWriter error)
    {
        if (args.Count == 0)
            return null;

        var rest = args.Skip(1).ToList();
        switch (args[0].ToLowerInvariant())
        {
            case "--version" or "version":
                output.WriteLine(version);
                return Done;

            case "help":
            case var first when IsHelp(first):
                output.Write(Help(version));
                return Done;

            case "keyterms" or "keyterm" or "replacements" or "replacement" when rest.Any(IsHelp):
                output.Write(Help(version));
                return Done;

            case "keyterms" or "keyterm":
                return Keyterms(rest, store, output, error);

            case "replacements" or "replacement":
                return Replacements(rest, store, output, error);

            // It used to open a window, which is no answer to somebody who has mistyped.
            case ['-', ..]:
                return Wrong($"There is no option {args[0]}.", error);

            // A folder stands alone. This one has a space in it and no quotes, or is a command nobody knows.
            case var _ when rest.Count > 0:
                return Wrong($"There is no command {args[0]}, and a folder with a space in it has to be in quotes.", error);

            default:
                return null;
        }
    }

    private static bool IsHelp(string arg) => arg.ToLowerInvariant() is "-?" or "/?" or "-h" or "/h" or "-help" or "/help" or "--help";

    private static int Wrong(string what, TextWriter error)
    {
        error.WriteLine($"{what} See mumblr --help.");
        return NotUnderstood;
    }

    // ---------------------------------------------------------------- keyterms

    private static int Keyterms(List<string> args, ConfigStore store, TextWriter output, TextWriter error)
    {
        var options = args.Where(arg => arg.StartsWith('-')).ToList();

        // Somebody who has a list passes it on as it is, all of it in one pair of quotes. Its empty lines are nothing that
        // was asked for; nothing but an empty one is, and gets refused.
        var terms = args.Skip(1).Except(options)
            .SelectMany(arg => arg.Split(['\r', '\n', '\t'])).Select(term => term.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (terms.Count > 1)
            terms.Remove("");
        var toTheTop = options.Remove("--top");

        return (args.FirstOrDefault()?.ToLowerInvariant(), terms.Count, options.Count) switch
        {
            (_, _, > 0) => Wrong($"There is no option {options[0]}.", error),
            (null or "list", 0, _) when !toTheTop => List(store, output, error, config => config.Keyterms),
            ("add", > 0, _) => AddKeyterms(terms, toTheTop, store, output, error),
            ("remove", > 0, _) when !toTheTop => RemoveKeyterms(terms, store, output, error),
            _ => Wrong("Keyterms can be listed, or one or more of them added or removed.", error),
        };
    }

    private static int AddKeyterms(List<string> terms, bool toTheTop, ConfigStore store, TextWriter output, TextWriter error)
    {
        var refused = terms.Where(term => term.Length is 0 || term.Length > KeytermLimits.Batch.MaxTermLength || !KeytermPlanner.IsAcceptable(term)).ToList();
        var said = new List<string>();
        var count = 0;

        var wasSaved = Change(store, error, config =>
        {
            said.Clear();
            var list = config.Keyterms;
            var place = 0;
            var isChanged = false;

            foreach (var term in terms.Except(refused))
            {
                var at = list.FindIndex(known => known.Trim().Equals(term, StringComparison.OrdinalIgnoreCase));
                var known = at < 0 ? null : list[at];

                // Another spelling of the same word is a correction. Both of them would be one too many.
                said.Add(known is null ? $"Added {term}." : known == term ? $"{term} was there already." : $"Changed {known} to {term}.");
                isChanged |= known != term || (toTheTop && at != place);

                if (at >= 0 && !toTheTop)
                {
                    list[at] = term;
                    continue;
                }

                if (at >= 0)
                    list.RemoveAt(at);
                list.Insert(toTheTop ? place++ : list.Count, term);
            }

            count = list.Count;
            return isChanged;
        });

        if (!wasSaved)
            return Refused;

        said.ForEach(output.WriteLine);
        if (said.Count > 0)
            output.WriteLine($"{count} {(count == 1 ? "keyterm" : "keyterms")}, from the next recording on.");

        foreach (var term in refused)
            error.WriteLine($"\"{term}\" was not added. A keyterm has at most {KeytermPlanner.MaxWords} words and {KeytermLimits.Batch.MaxTermLength} characters, and none of < > {{ }} [ ] \\");
        return refused.Count == 0 ? Done : Refused;
    }

    private static int RemoveKeyterms(List<string> terms, ConfigStore store, TextWriter output, TextWriter error) =>
        Remove(terms, store, output, error, (config, term) => config.Keyterms.RemoveAll(known => known.Trim().Equals(term, StringComparison.OrdinalIgnoreCase)) > 0);

    // ---------------------------------------------------------------- replacements

    private static int Replacements(List<string> args, ConfigStore store, TextWriter output, TextWriter error) =>
        // No options here, so what begins with a dash is a word: somebody may say "dash" and mean one.
        (args.FirstOrDefault()?.ToLowerInvariant(), args.Count) switch
        {
            (null or "list", <= 1) => List(store, output, error, config => config.Dictionary.Select(pair => $"{pair.Key} -> {pair.Value}")),
            ("add", 3) => AddReplacement(args[1].Trim(), args[2], store, output, error),
            ("remove", > 1) => Remove(args.Skip(1).Select(heard => heard.Trim()).ToList(), store, output, error, (config, heard) => KeyOf(heard, config) is { } key && config.Dictionary.Remove(key)),
            ("add", _) => Wrong("A replacement is two things: what is written, and what is meant. Put each in quotes.", error),
            _ => Wrong("Replacements can be listed, added one at a time, or removed.", error),
        };

    private static int AddReplacement(string heard, string meant, ConfigStore store, TextWriter output, TextWriter error)
    {
        if (heard.Length == 0)
            return Wrong("What is to be replaced is empty.", error);

        var said = string.Empty;
        var wasSaved = Change(store, error, config =>
        {
            heard = KeyOf(heard, config) ?? heard;
            var was = config.Dictionary.GetValueOrDefault(heard);
            said = was == meant ? "was there already" : was is null ? "added" : $"changed, it was {was}";
            config.Dictionary[heard] = meant;
            return was != meant;
        });

        if (!wasSaved)
            return Refused;

        output.WriteLine($"{heard} -> {meant}: {said}.");
        return Done;
    }

    /// <summary>A replacement is found in whatever case, so two that differ in nothing else are the same one.</summary>
    private static string? KeyOf(string heard, MumblrConfig config) =>
        config.Dictionary.Keys.FirstOrDefault(key => key.Trim().Equals(heard, StringComparison.OrdinalIgnoreCase));

    // ---------------------------------------------------------------- both

    private static int List(ConfigStore store, TextWriter output, TextWriter error, Func<MumblrConfig, IEnumerable<string>> what)
    {
        try
        {
            var loaded = store.LoadPatiently();
            if (loaded.Broken)
                return CannotRead(store, error);

            foreach (var line in what(loaded.Config))
                output.WriteLine(line);
            return Done;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"The settings cannot be read at the moment: {ex.Message}");
            return Refused;
        }
    }

    private static int Remove(List<string> items, ConfigStore store, TextWriter output, TextWriter error, Func<MumblrConfig, string, bool> remove)
    {
        List<string> gone = [];
        if (!Change(store, error, config => (gone = items.Where(item => remove(config, item)).ToList()).Count > 0))
            return Refused;

        foreach (var item in gone)
            output.WriteLine($"Removed {item}.");
        foreach (var item in items.Except(gone))
            error.WriteLine($"{item} is not in the list.");
        return gone.Count == items.Count ? Done : Refused;
    }

    private static bool Change(ConfigStore store, TextWriter error, Func<MumblrConfig, bool> change)
    {
        try
        {
            if (store.Change(change))
                return true;

            CannotRead(store, error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Nothing was changed, something else has the settings or they may not be written: {ex.Message}");
        }

        return false;
    }

    private static int CannotRead(ConfigStore store, TextWriter error)
    {
        // Whoever reads this may be an agent, and do what it says.
        error.WriteLine($"There is a mistake in the settings file, and nothing was done. Do not delete it, all settings are in it. Tell the user: {store.ConfigPath}");
        return Refused;
    }

    /// <summary>80 columns, and nothing but ASCII: a console may be set to any of the old character sets.</summary>
    internal static string Help(string version) => $"""
        mumblr {version} - think out loud, get a prompt

        A dictation window for Windows. It writes down what somebody says as markdown in
        a folder, and hands it to Claude Code or whatever else they work with.

        mumblr [folder]                          open the window; the text goes into that
                                                 folder, without one into the current one
        mumblr keyterms                          list the keyterms
        mumblr keyterms add <term>...            add some; with --top before all others
        mumblr keyterms remove <term>...         take some out
        mumblr replacements                      list the replacements
        mumblr replacements add <heard> <meant>  add one
        mumblr replacements remove <heard>...    take some out
        mumblr --version
        mumblr --help                            this, also -? and -h

        Put everything that has a space or a special character in it in quotes. A folder
        with the name of a command is written .\keyterms. The exit code is 0 if everything
        was done, 1 if something was not, and 2 if the command makes no sense.

        KEYTERMS are names and terms somebody says, spelled the way they should come out.
        Speech-to-text listens for them. At most {KeytermPlanner.MaxWords} words and {KeytermLimits.Batch.MaxTermLength} characters each, and there
        is room for thousands. What is said most belongs at the top. They go to
        ElevenLabs with every recording, so nothing confidential.

        REPLACEMENTS are for what comes out wrong all the same: <heard> is what it writes,
        <meant> what is put in its place, every time. They stay on this computer.

        IF YOU ARE AN AGENT and get text that begins with "{CopyConfig.DefaultNote}", it was
        spoken, and a name in it may have been misheard. If the same name is wrong more
        than once, write it down with its right spelling:

            mumblr keyterms add "Vallaki"

        If it is still wrong in later texts, replace what comes out instead:

            mumblr replacements add "Wallachie" "Vallaki"

        Open windows follow by themselves, and a change counts from the next recording on.
        All settings are in the window, under Settings in the ... menu.
        https://github.com/0xMMA/mumblr

        """;
}
