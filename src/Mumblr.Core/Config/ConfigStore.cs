using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mumblr.Core.Config;

/// <summary>What a load produced: the config to work with, and whether the file was readable.</summary>
/// <param name="Config">The parsed file, or a first-run default when it could not be parsed.</param>
/// <param name="Broken">True when the file exists but could not be read or parsed.</param>
/// <param name="Problem">Why, when it is the file that could not be got at and not what is in it.</param>
public sealed record ConfigLoad(MumblrConfig Config, bool Broken, Exception? Problem = null);

/// <summary>Loads and saves <see cref="MumblrConfig"/> as a single JSON file.</summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    /// <summary>
    /// The text last read from or written to the file. Every window saves the whole config -
    /// picking a microphone is a save - so a watcher needs to tell a change by another window from
    /// the echo of its own write.
    /// </summary>
    private string? lastSeen;

    public ConfigStore(string configPath) => ConfigPath = configPath;

    public string ConfigPath { get; }

    public static string DefaultConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "mumblr",
        "config.json");

    public static ConfigStore Default() => new(DefaultConfigPath);

    public MumblrConfig Load() => LoadDetailed().Config;

    /// <summary>
    /// The same load, plus whether the file could actually be read. The difference matters to
    /// anyone who reloads while the app is running: adopting defaults there and saving them back
    /// on the next setting change would erase the file the user is in the middle of fixing.
    /// </summary>
    public ConfigLoad LoadDetailed()
    {
        if (!File.Exists(ConfigPath))
        {
            var fresh = Unknown();
            TrySave(fresh);
            return new ConfigLoad(fresh, Broken: false);
        }

        try
        {
            var raw = File.ReadAllText(ConfigPath);
            lastSeen = raw;

            var config = Parse(raw);

            if (ConfigMigration.Apply(config))
                TrySave(config);

            return new ConfigLoad(config, Broken: false);
        }
        catch (Exception ex)
        {
            // A broken config must never stop the app from recording, so a caller that has nothing
            // yet - the constructor - gets defaults. It is left on disk exactly as it is, and the
            // caller is told, because silently replacing it is how a typo costs every setting.
            return new ConfigLoad(Unknown(), Broken: true, ex is IOException or UnauthorizedAccessException ? ex : null);
        }
    }

    /// <summary>
    /// For a command, which has nothing to go on with. Another program that has the file open for a moment is waited
    /// for, and throws when it does not let go; broken is only what nobody can read.
    /// </summary>
    public ConfigLoad LoadPatiently()
    {
        for (var left = 20; ; left--)
        {
            var loaded = LoadDetailed();
            if (loaded.Problem is null)
                return loaded;
            if (left == 0)
                throw loaded.Problem;
            Thread.Sleep(50);
        }
    }

    /// <summary>
    /// A config nobody has chosen anything in - a first run, or a file that could not be read. The
    /// global chords start off: one that collides with a game or another tool starts a recording
    /// nobody wanted, and a file that says off must not come back on because of a stray comma.
    /// A file that merely lacks the key is different - it predates the switch and keeps its chords.
    /// </summary>
    private static MumblrConfig Unknown()
    {
        var config = new MumblrConfig();
        config.Hotkeys.Enabled = false;
        return config;
    }

    /// <summary>
    /// Nulls are dropped before deserialization, so a hand-edited <c>"sttMode": null</c> costs
    /// that one key its default instead of throwing - which used to cost the whole file, silently,
    /// because the throw was indistinguishable from a broken config. Applies to every value type,
    /// every list entry and every dictionary value, at any depth.
    /// </summary>
    private static MumblrConfig Parse(string json)
    {
        var node = JsonNode.Parse(json);
        StripNulls(node);
        return node.Deserialize<MumblrConfig>(Options) ?? Unknown();
    }

    private static void StripNulls(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Where(pair => pair.Value is null).Select(pair => pair.Key).ToList())
                    o.Remove(key);
                foreach (var value in o.Select(pair => pair.Value))
                    StripNulls(value);
                break;

            case JsonArray a:
                for (var i = a.Count - 1; i >= 0; i--)
                    if (a[i] is null)
                        a.RemoveAt(i);
                    else
                        StripNulls(a[i]);
                break;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
            // The move already failed; a leftover temp file is not what the caller needs to hear.
        }
    }

    /// <summary>A default or a migration that cannot be written back still applies in memory; the app starts.</summary>
    private void TrySave(MumblrConfig config)
    {
        try
        {
            Save(config);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// Written to a sibling file and moved into place, so a second mumblr instance reading the
    /// config at the same moment sees the old file or the new one, never a truncated one - which
    /// would deserialize as broken, load as defaults, and be saved back over the user's settings.
    /// </summary>
    public void Save(MumblrConfig config)
    {
        var dir = Path.GetDirectoryName(ConfigPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // Named per process: two mumblr windows share this file, and one temp name would let them
        // write the same one and move a half-finished file into place.
        var temporary = $"{ConfigPath}.{Environment.ProcessId}.tmp";
        var json = JsonSerializer.Serialize(config, Options);
        File.WriteAllText(temporary, json);

        try
        {
            File.Move(temporary, ConfigPath, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }

        lastSeen = json;
    }

    /// <summary>
    /// Read, changed and written in one go, for a command that has no window: several of them at once wait for each
    /// other, or the last one would take the others back. False when the file cannot be read, and then it is left
    /// alone. The change says whether there was one.
    /// </summary>
    public bool Change(Func<MumblrConfig, bool> change)
    {
        using var turn = new Mutex(false, "mumblr-settings");
        try
        {
            turn.WaitOne();
        }
        catch (AbandonedMutexException)
        {
            // Somebody was killed in the middle of it. The file is whole all the same, see Save.
        }

        try
        {
            for (var left = 20; ; left--)
            {
                var loaded = LoadPatiently();
                if (loaded.Broken)
                    return false;
                if (!change(loaded.Config))
                    return true;

                try
                {
                    Save(loaded.Config);
                    return true;
                }
                catch (Exception ex) when (left > 0 && ex is IOException or UnauthorizedAccessException)
                {
                    // Every open window reads the file the moment it changes, and Windows does not replace one that
                    // is being read. By then it may also have changed again, so from the top.
                    Thread.Sleep(50);
                }
            }
        }
        finally
        {
            turn.ReleaseMutex();
        }
    }

    /// <summary>
    /// True when the file holds something other than what this store last read or wrote - which is
    /// the only interesting case for a watcher, since the app's own saves fire the same events.
    /// </summary>
    public bool ChangedOnDisk()
    {
        try
        {
            return File.ReadAllText(ConfigPath) != lastSeen;
        }
        catch (Exception)
        {
            // Gone, locked, or caught mid-move. Nothing to reload from right now, and the write
            // that is landing raises its own event.
            return false;
        }
    }
}
