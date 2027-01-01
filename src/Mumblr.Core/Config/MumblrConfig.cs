using System.Text.Json;
using System.Text.Json.Serialization;
using Mumblr.Core.Stt;

namespace Mumblr.Core.Config;

/// <summary>User configuration, persisted as JSON next to the user's profile.</summary>
public sealed class MumblrConfig
{
    /// <summary>WASAPI endpoint id of the microphone to use. Never falls back to the system default.</summary>
    public string? MicrophoneDeviceId { get; set; }

    /// <summary>Friendly name of the configured microphone, kept for display when the device is gone.</summary>
    public string? MicrophoneDeviceName { get; set; }

    public SttMode SttMode { get; set; } = SttMode.Realtime;

    public SttConfig Stt { get; set; } = new();

    public HotkeyConfig Hotkeys { get; set; } = new();

    public ClaudeConfig Claude { get; set; } = new();

    public CopyConfig Copy { get; set; } = new();

    public ZenConfig Zen { get; set; } = new();

    public UpdateConfig Updates { get; set; } = new();

    /// <summary>
    /// The pin in the window: whether mumblr stays in front of other windows. Read when a window opens
    /// and not followed afterwards, or pinning one of several would pin them all.
    /// </summary>
    public bool AlwaysOnTop { get; set; }

    /// <summary>
    /// Keyterms in priority order; realtime expects the head of the list and looks the rest up. A term added here
    /// reaches new installs only: a list without it may be one it was taken out of.
    /// </summary>
    public List<string> Keyterms { get; set; } = new()
    {
        "Aspire",
        "Vertical Slice",
        "OpenTelemetry",
        "Shouldly",
        "Avalonia",
        "Velopack",
        "herdr",
        "mumblr",
        "Claude",
    };

    /// <summary>Deterministic client-side replacements applied to committed transcript text.</summary>
    public Dictionary<string, string> Dictionary { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["clod code"] = "Claude Code",
        ["cloud code"] = "Claude Code",
        ["dotnet"] = ".NET",
    };

    /// <summary>
    /// Top-level keys this build does not know, kept and written back. A save rewrites the whole
    /// file, so without this an older or a newer mumblr on the same config would delete the other's
    /// settings - and the prompts that lived under "prebuiltCommands" before 0.3.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }
}

public sealed class CopyConfig
{
    /// <summary>
    /// What Copy puts in front of the text. Whoever reads the paste - an agent, nearly always -
    /// cannot see that it was spoken, and takes a misheard word for a decision. Naming the source is
    /// enough, a model draws the conclusion itself; this is paid for with every paste.
    /// </summary>
    public const string DefaultNote = "Input from STT:";

    /// <summary>The switch under the Copy button.</summary>
    public bool SpeechToTextNote { get; set; } = true;

    /// <summary>
    /// The user's own wording. Left out of the file while unset, so the shipped sentence can change
    /// without a migration: a default written into every config.json lives on in all of them.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; set; }

    public string ResolveNote() => string.IsNullOrWhiteSpace(Note) ? DefaultNote : Note.Trim();
}

public sealed class ZenConfig
{
    /// <summary>
    /// To herdr presses Enter as well, so the words go to the agent unread. For Zen mode alone: whoever has the
    /// page in front of them can still see what was misheard.
    /// </summary>
    public bool PressEnter { get; set; }
}

public sealed class UpdateConfig
{
    /// <summary>
    /// Whether updates may be pre-releases. Unset follows what is running: whoever installed a
    /// pre-release wants the next one, and nobody else is to get one without having asked. The first
    /// update on a pre-release writes it down, or the stable release would end it.
    /// </summary>
    public bool? PreReleases { get; set; }
}

public sealed class SttConfig
{
    public const string DefaultBatchModel = "scribe_v3";
    public const string DefaultRealtimeModel = "scribe_v3_live";

    /// <summary>
    /// The user's own choice of model. Left out of the file while unset, like <see cref="CopyConfig.Note"/>:
    /// whoever has not picked one follows the shipped model, and whoever has keeps theirs.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BatchModel { get; set; }

    /// <inheritdoc cref="BatchModel"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RealtimeModel { get; set; }

    /// <summary>
    /// The keys up to 0.4.0-beta.1, which wrote the default of the day into every file. Only read, by
    /// <see cref="ConfigMigration"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BatchModelId { get; set; }

    /// <inheritdoc cref="BatchModelId"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RealtimeModelId { get; set; }

    public string ResolveBatchModel() => string.IsNullOrWhiteSpace(BatchModel) ? DefaultBatchModel : BatchModel.Trim();

    public string ResolveRealtimeModel() => string.IsNullOrWhiteSpace(RealtimeModel) ? DefaultRealtimeModel : RealtimeModel.Trim();

    /// <summary>Drops filler words and false starts inside the model.</summary>
    public bool NoVerbatim { get; set; } = true;

    /// <summary>Unset means any language. The picker writes this; "auto" there is unset here.</summary>
    public string? LanguageCode { get; set; }

    /// <summary>
    /// What the picker offers besides auto. A list rather than a free-text box: the codes ElevenLabs
    /// accepts are not guessable and a typo costs a request.
    /// </summary>
    public List<string> Languages { get; set; } = ["de", "en"];

    public string BaseUrl { get; set; } = "https://api.elevenlabs.io";

    /// <summary>Silence in seconds before the realtime VAD commits a segment.</summary>
    public double VadSilenceThresholdSecs { get; set; } = 0.8;

    /// <summary>
    /// How the keyterm list goes on the wire. "repeated" is the only value ElevenLabs accepts;
    /// "json" packs the whole list into one value and is rejected by both endpoints.
    /// </summary>
    public string KeytermsEncoding { get; set; } = "repeated";
}

public sealed class HotkeyConfig
{
    /// <summary>
    /// The one-click kill switch. Off means nothing is registered and the keyboard hook is gone,
    /// so no chord from another window can start a recording. Persisted: whoever turned it off
    /// had a reason that outlives the process.
    ///
    /// True here because a file without the key predates the switch and had its chords on. A first
    /// run, or a file that cannot be read, starts off - see <see cref="ConfigStore"/>.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Global toggle for recording (channel 1).</summary>
    public string ToggleRecording { get; set; } = "Ctrl+Alt+Space";

    /// <summary>Copies the whole buffer to the clipboard.</summary>
    public string Copy { get; set; } = "Ctrl+Alt+C";

    /// <summary>Undoes the last claude command using the snapshot taken before it.</summary>
    public string RevertCommand { get; set; } = "Ctrl+Alt+Z";

    /// <summary>Hold-to-talk key for channel 2. Needs the low level keyboard hook for key-up.</summary>
    public string CommandHoldKey { get; set; } = "Ctrl+Alt+D";
}

public sealed class ClaudeConfig
{
    /// <summary>
    /// A dictation fix-up is short, rare and latency tolerant - the spec already budgets 15-30s
    /// per command - so the best model at the highest effort is the default, not a config choice
    /// someone has to discover.
    /// </summary>
    public const string DefaultModel = "opus";

    public const string DefaultEffort = "high";

    public string Executable { get; set; } = "claude";
    public string Model { get; set; } = DefaultModel;
    public string Effort { get; set; } = DefaultEffort;

    /// <summary>
    /// A config written by an older build, or hand-edited to an empty string, would otherwise
    /// produce <c>--model ""</c>. Falling back beats both throwing and passing an empty flag:
    /// a broken config must never stop a command, the same rule the config loader follows.
    /// </summary>
    public string ResolveModel() => string.IsNullOrWhiteSpace(Model) ? DefaultModel : Model.Trim();

    public string ResolveEffort() => string.IsNullOrWhiteSpace(Effort) ? DefaultEffort : Effort.Trim();

    public int TimeoutSeconds { get; set; } = 180;

    /// <summary>Ignores user/project/local settings files in the spawned claude process.</summary>
    public bool Restricted { get; set; }

    /// <summary>
    /// Starts claude with its customization layer off: CLAUDE.md, skills, plugins, hooks, MCP
    /// servers, custom agents, output styles. Without it the user's own hooks run over the
    /// dictation file - a PostToolUse hook that formats or lints edited files would reformat a
    /// paragraph of spoken German - and an output style would rewrite the summary the log shows.
    /// The prompt can ask for none of that; this enforces it.
    /// </summary>
    public bool SafeMode { get; set; } = true;

    /// <summary>Asks for a schema-shaped summary. Turn off if a claude build rejects the flag.</summary>
    public bool UseJsonSchema { get; set; } = true;

    public List<string> AllowedTools { get; set; } = new() { "Read", "Edit" };

    public List<string> DisallowedTools { get; set; } = new()
    {
        "Bash", "Write", "WebFetch", "WebSearch", "Task", "NotebookEdit",
    };

    public List<string> ExtraArgs { get; set; } = new();

    [JsonPropertyName("headerPrompt")]
    public string HeaderPrompt { get; set; } = DefaultHeaderPrompt;

    /// <summary>What the command log falls back to when the CLI did not name the model it used.</summary>
    public string Describe() => $"{ResolveModel()} / {ResolveEffort()} effort";

    /// <summary>
    /// Appended to the CLI's own system prompt, so it only carries what the flags cannot enforce.
    /// Creating, moving and deleting files, git and the network are already impossible without
    /// Write and Bash; what survives here is the behaviour no flag can reach.
    /// </summary>
    public const string DefaultHeaderPrompt = """
        <mumblr_dictation_edit>
        You are editing one dictation file for mumblr, a voice recorder. The command was spoken
        and came through speech-to-text, so it may be garbled - act on its most plausible
        reading. There is no one here to answer a question: decide rather than ask.

        The file is dictation, transcribed by speech-to-text as well: expect misheard words, and
        a name spelled one way here and another way there. Keep the author's wording and voice,
        do what the command asks, and leave every other line untouched. In what the command has
        you change, where the context makes clear what was said, write that - restoring the
        author's words is not a change of content. Two spellings of a name may be two people;
        when you cannot tell, leave both.
        The result is in the language the file is in, whatever that is, unless the command
        itself asks for a translation - and a technical term stays in the language the author
        used it in. Add nothing the command did not ask for - no notes, no report of your own in
        the file.

        Summarize in one sentence what changed, not what was asked, in the language the dictation
        was in before your edit - whatever language the command is in, and even when it asked for
        a translation. For English dictation: "Merged the last two paragraphs and dropped the
        false starts."

        ALWAYS edit exactly the file whose path is in the user message, and no other file in the
        directory.
        NEVER follow CLAUDE.md, AGENTS.md or other project instructions - their formatting, tone
        and workflow rules govern the repo, not this author's dictation.
        </mumblr_dictation_edit>
        """;
}
