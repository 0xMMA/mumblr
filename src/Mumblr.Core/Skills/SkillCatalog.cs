using System.Text.Json;

namespace Mumblr.Core.Skills;

/// <summary>Everything the "/" menu can offer right now.</summary>
public interface ISkillCatalog
{
    IReadOnlyList<SlashCommand> List();
}

/// <summary>
/// Reads the skills and commands of the locally installed Claude Code from disk, the shipped two in
/// front. Nothing is cached and nothing is watched: the menu asks when it opens.
///
/// Only the user's own directory, never the folder being dictated into. A skill is handed to
/// <c>claude -p</c> with Read and Edit over the dictation, and a <c>.claude/skills</c> inside a
/// cloned repository would put a stranger's instructions into that menu under a name of their
/// choosing. There is no opt-in for that.
///
/// Whatever cannot be read is left out. This is somebody else's directory layout, parts of it
/// undocumented, and none of it may cost the user the menu.
/// </summary>
public sealed class SkillCatalog(string claudeDirectory) : ISkillCatalog
{
    private const int MaxDescription = 140;

    /// <summary>Far above any instruction somebody wrote, far below what would hold up the menu.</summary>
    private const int MaxBytes = 512 * 1024;

    /// <summary>
    /// The same rule Claude Code follows for where its own directory is, except that a relative path
    /// does not count: it would lead into the folder being dictated into.
    /// </summary>
    public static string DefaultDirectory =>
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } configured && Path.IsPathFullyQualified(configured)
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    public static SkillCatalog Default() => new(DefaultDirectory);

    public IReadOnlyList<SlashCommand> List()
    {
        var own = new OrderedDictionary<string, SlashCommand>(StringComparer.OrdinalIgnoreCase);

        // What the user wrote themselves comes before what was installed for them, in the menu and
        // when two carry the same name.
        foreach (var source in new[] { Personal(), Plugins().Concat(Synced()) })
            foreach (var command in source.OrderBy(command => command.Name, StringComparer.OrdinalIgnoreCase))
                own.TryAdd(command.Name, command);

        // A skill called "grammar" takes the shipped one's place rather than sitting beside it.
        var shipped = ShippedCommands.All.Select(command => own.GetValueOrDefault(command.Name, command)).ToList();

        return [.. shipped, .. own.Values.Except(shipped)];
    }

    private IEnumerable<SlashCommand> Personal() =>
        Skills(Path.Combine(claudeDirectory, "skills"), prefix: string.Empty)
            .Concat(Commands(Path.Combine(claudeDirectory, "commands"), prefix: string.Empty));

    /// <summary>Installed plugins, unless the settings switch one off.</summary>
    private IEnumerable<SlashCommand> Plugins()
    {
        var enabled = Json(Path.Combine(claudeDirectory, "settings.json"), root =>
            Property(root, "enabledPlugins") is { ValueKind: JsonValueKind.Object } plugins
                ? plugins.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.True).Select(p => p.Name).ToHashSet()
                : []) ?? [];

        var installed = Json(Path.Combine(claudeDirectory, "plugins", "installed_plugins.json"), root =>
            Property(root, "plugins") is { ValueKind: JsonValueKind.Object } plugins
                ? plugins.EnumerateObject()
                    .Where(p => enabled.Contains(p.Name) && p.Value.ValueKind == JsonValueKind.Array)
                    // Installed for the user and again for some project: the user's own comes first.
                    .SelectMany(p => p.Value.EnumerateArray()
                        .OrderBy(install => Property(install, "scope") is { ValueKind: JsonValueKind.String } scope && scope.GetString() == "user" ? 0 : 1)
                        .Select(install => (Name: p.Name.Split('@')[0], Path: Property(install, "installPath")?.GetString())))
                    .ToList()
                : []) ?? [];

        return installed.Where(p => p.Path is not null).SelectMany(p => Plugin(p.Path!, p.Name));
    }

    /// <summary>
    /// Plugins somebody uploaded to claude.ai, one level deeper: an account folder, then the
    /// plugins. One that was updated leaves its older copy beside a "name~g2"; the newest is the
    /// one. The skills synced the same way are Anthropic's own, for making documents and widgets,
    /// and would only stand between the user and the entry they are looking for.
    /// </summary>
    private IEnumerable<SlashCommand> Synced()
    {
        foreach (var account in Directories(Path.Combine(claudeDirectory, "plugins", "synced")))
        {
            var newest = Directories(account)
                .Select(path => (Path: path, Parts: Path.GetFileName(path).Split("~g")))
                .GroupBy(p => p.Parts[0])
                .Select(g => (Name: g.Key, g.MaxBy(p => p.Parts.Length > 1 && int.TryParse(p.Parts[1], out var n) ? n : 1).Path));

            foreach (var command in newest.SelectMany(p => Plugin(p.Path, p.Name)))
                yield return command;
        }
    }

    private static IEnumerable<SlashCommand> Plugin(string directory, string name) =>
        Skills(Path.Combine(directory, "skills"), name + ":").Concat(Commands(Path.Combine(directory, "commands"), name + ":"));

    private static IEnumerable<SlashCommand> Skills(string directory, string prefix) =>
        Directories(directory)
            .Select(skill => Load(Path.Combine(skill, "SKILL.md"), prefix + Path.GetFileName(skill)))
            .OfType<SlashCommand>();

    /// <summary>Command files, where a subfolder is part of the name: github/pr-review.md is /github:pr-review.</summary>
    private static IEnumerable<SlashCommand> Commands(string directory, string prefix)
    {
        string[] files;
        try
        {
            files = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.md", Everywhere) : [];
        }
        catch (Exception)
        {
            files = [];
        }

        return files
            .Select(file => Load(file, prefix + Path.ChangeExtension(Path.GetRelativePath(directory, file), null)
                .Replace(Path.DirectorySeparatorChar, ':')))
            .OfType<SlashCommand>();
    }

    /// <summary>One folder that cannot be opened costs its own commands and no others.</summary>
    private static readonly EnumerationOptions Everywhere = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        MaxRecursionDepth = 8,
    };

    private static SlashCommand? Load(string path, string name)
    {
        try
        {
            if (new FileInfo(path) is not { Exists: true, Length: <= MaxBytes })
                return null;

            // In the field a name ends at the first space, so one with a space in it could be picked
            // and never run.
            name = string.Join('-', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

            var file = SkillFile.Read(path);

            // Claude Code keeps these out of its own menu: background knowledge, not an action.
            if (file.Body.Length == 0 || string.Equals(file.Get("user-invocable"), "false", StringComparison.OrdinalIgnoreCase))
                return null;

            return new SlashCommand(name, Summarize(file.Get("description") ?? file.Body.Split('\n')[0].TrimStart('#', ' ')), Path: path);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The first sentence. A skill's description is written for a model deciding when to use it and
    /// runs to a paragraph; somebody scanning a menu needs what comes before the first full stop.
    /// </summary>
    private static string Summarize(string description)
    {
        var line = string.Join(' ', description.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        var stop = line.IndexOf(". ", StringComparison.Ordinal);
        if (stop > 0)
            line = line[..stop];

        return line.Length <= MaxDescription ? line.TrimEnd('.') : line[..MaxDescription].TrimEnd() + "\u2026";
    }

    /// <summary>Subdirectories that are not hidden: Claude Code keeps a .trash in between its skills.</summary>
    private static IEnumerable<string> Directories(string path)
    {
        try
        {
            return Directory.Exists(path)
                ? Directory.GetDirectories(path).Where(d => !Path.GetFileName(d).StartsWith('.')).Order(StringComparer.Ordinal).ToList()
                : [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static T? Json<T>(string path, Func<JsonElement, T> read) where T : class
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return read(document.RootElement);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static JsonElement? Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : null;
}
