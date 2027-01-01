using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mumblr.App.Attention;
using Mumblr.App.Config;
using Mumblr.App.Audio;
using Mumblr.App.Herdr;
using Mumblr.App.Hotkeys;
using Mumblr.App.Updates;
using Mumblr.Core.Audio;
using Mumblr.Core.Commands;
using Mumblr.Core.Config;
using Mumblr.Core.Documents;
using Mumblr.Core.Herdr;
using Mumblr.Core.Hotkeys;
using Mumblr.Core.Skills;
using Mumblr.Core.State;
using Mumblr.Core.Stt;
using Mumblr.Core.Text;

namespace Mumblr.App.ViewModels;

/// <summary>
/// Wires the state machine to the two channels: dictation into the editor, spoken commands into
/// <c>claude -p</c>. Every writer transition goes through <see cref="SessionStateMachine"/>.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IEditorHost editor;
    private readonly ConfigStore configStore;

    /// <summary>What a "/" in the command field can name.</summary>
    private readonly ISkillCatalog skills;
    private readonly SessionStateMachine machine = new();

    /// <summary>
    /// The edits still standing, the newest on top. The entries of the history themselves, so that what a row
    /// offers to undo and what an undo takes back cannot be two things.
    /// </summary>
    private readonly Stack<CommandLogItem> standing = new();

    /// <summary>Without a limit of its own: how long a request may take depends on how long the recording is.</summary>
    private readonly HttpClient http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly IAudioDeviceEnumerator deviceEnumerator;
    private readonly IAudioCapture capture;
    private readonly IHotkeyService hotkeys;
    private readonly IAttentionService attention;
    private readonly IClaudeCommandRunner claudeRunner;
    private readonly ISttEngineFactory engineFactory;
    private readonly IUpdateService updates;
    private readonly IHerdr herdr;
    private readonly ConcurrentQueue<string> pendingSegments = new();
    private readonly object wavGate = new();
    private readonly object clipGate = new();

    private MumblrConfig config;
    private TextPostProcessor postProcessor;
    private DictationDocument? document;
    private WavWriter? wavWriter;
    private ISttEngine? engine;
    private MemoryStream? commandClip;
    private CommandLogItem? activeCommand;

    /// <summary>Set by the failure paths of the running recording; cleared only when one starts.</summary>
    private string? recordingFailure;

    /// <summary>
    /// A command has been asked for and channel 1 is still being paused for it. The command exists -
    /// it is on the screen and can be cancelled - but the machine does not say Commanding yet.
    /// </summary>
    private bool commandStarting;

    /// <summary>
    /// A recording on its way up. Connecting takes a moment in which the machine still says Idle, and
    /// whoever acts on that ends up with a second backend, or with a microphone nobody closes.
    /// </summary>
    private Task? recordingStart;

    /// <summary>The backend on its way up. The microphone is open already, so whoever ends the take waits for it.</summary>
    private Task engineConnecting = Task.CompletedTask;

    /// <summary>The backend being closed. Whoever needs its last words waits for this one.</summary>
    private Task engineClosing = Task.CompletedTask;

    /// <summary>The part of it that needs no UI thread, for the one caller that blocks it.</summary>
    private Task engineStop = Task.CompletedTask;

    /// <summary>
    /// Carries a stop across a command that started inside its pause window. Stopping a realtime
    /// backend waits for the last segment or five seconds, and a command pressed in there reaches
    /// Commanding first - so TryStopRecording fails and the command would resume the recording the
    /// user just ended. Set before that await, consumed by whoever gets to finish the stop.
    /// </summary>
    private bool stopRequested;

    /// <summary>True while the global chords are actually registered, so tooltips can name them.</summary>
    private bool hotkeysActive;

    /// <summary>Another window wrote the shared config while this one was busy. Applied on the way back to Idle.</summary>
    private bool configReloadPending;

    /// <summary>
    /// The config file exists but could not be parsed. Nothing is written to it while that is so: what
    /// this session runs on would replace every keyterm in it for the sake of one typo.
    ///
    /// Not readonly: saving the repaired file is how it gets fixed without a restart.
    /// </summary>
    private bool configBroken;

    private IDisposable? configWatcher;

    /// <summary>
    /// How a watcher is built, given a directory and a filter. A seam, not a setting: the headless
    /// tests would otherwise run real FileSystemWatchers over their workspace and post events into
    /// the dispatcher they pump.
    /// </summary>
    private readonly Func<string, string, Action, IDisposable> fileWatcherFactory;

    /// <summary>The window between a command being asked for and the Commanding state.</summary>
    private bool CommandStarting
    {
        get => commandStarting;
        set
        {
            commandStarting = value;
            RefreshPause();
            OnPropertyChanged(nameof(CanToggleHotkeys));
            ToggleHotkeysCommand.NotifyCanExecuteChanged();
        }
    }

    private void RefreshPause()
    {
        OnPropertyChanged(nameof(IsListening));
        RefreshLoss();
    }

    /// <summary>
    /// The entry the spoken path owns. EndCommandAsync ends this one or nothing: a key-up that
    /// arrives while a typed command runs used to fail that command's entry, unlock the editor
    /// and resume channel 1 underneath it.
    /// </summary>
    private CommandLogItem? spokenCommand;

    /// <summary>
    /// Claude has been at the file, and nothing has been read from it or written to it since. What is in it
    /// may be half an edit, and is not another program's change.
    /// </summary>
    private bool claudeHasFile;

    /// <summary>
    /// A key-up during the pause window - stopping a realtime backend waits up to five seconds -
    /// arrives before there is anything to end. Latched here so the release is not simply lost,
    /// which would leave the session stuck in Commanding with the microphone still running.
    /// </summary>
    private bool commandReleasedEarly;

    /// <summary>The window is gone. What was waiting for the end of a take must not go on after it.</summary>
    private bool isClosing;
    private bool capturingCommandClip;
    private int insertOffset;
    private bool suppressConfigSave = true;

    /// <summary>Long enough to read a sentence and decide against it, short enough to be gone before it is in the way.</summary>
    public static readonly TimeSpan EditCardLifetime = TimeSpan.FromSeconds(10);

    private readonly Countdown editCardExpiry;
    private readonly Countdown messageExpiry;
    private readonly Countdown copiedExpiry;
    private readonly Countdown sentExpiry;

    /// <summary>Ticks only while something is being timed: a take, or an edit.</summary>
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch take = new();

    public MainViewModel(string targetDirectory, IEditorHost editor)
        : this(targetDirectory, editor, ConfigStore.Default(), CreateDeviceEnumerator(), CreateCapture(), CreateHotkeys(),
            attention: editor as IAttentionService)
    {
    }

    public MainViewModel(
        string targetDirectory,
        IEditorHost editor,
        ConfigStore configStore,
        IAudioDeviceEnumerator deviceEnumerator,
        IAudioCapture capture,
        IHotkeyService hotkeys,
        IClaudeCommandRunner? claudeRunner = null,
        ISttEngineFactory? engineFactory = null,
        IUpdateService? updates = null,
        IAttentionService? attention = null,
        ISkillCatalog? skills = null,
        Func<string, string, Action, IDisposable>? fileWatcherFactory = null,
        IHerdr? herdr = null)
    {
        this.herdr = herdr ?? HerdrClient.Default();
        this.skills = skills ?? SkillCatalog.Default();
        this.fileWatcherFactory = fileWatcherFactory
            ?? ((directory, filter, changed) => new FileChangeWatcher(directory, filter, changed));
        this.updates = updates ?? new UpdateService();
        this.attention = attention ?? new NullAttention();
        this.editor = editor;
        this.configStore = configStore;
        this.deviceEnumerator = deviceEnumerator;
        this.capture = capture;
        this.hotkeys = hotkeys;

        TargetDirectory = targetDirectory;
        Composer = new ComposerViewModel(this.skills, RunTypedAsync);
        CommandLog.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasHistory));
            OnPropertyChanged(nameof(ShowsHistory));
        };

        editCardExpiry = new Countdown(EditCardLifetime, CloseEditCard);
        messageExpiry = new Countdown(TimeSpan.FromSeconds(5), () => MessageIsFresh = false);
        copiedExpiry = new Countdown(TimeSpan.FromSeconds(1.6), () => JustCopied = false);
        sentExpiry = new Countdown(TimeSpan.FromSeconds(1.6), () => JustSent = false);
        clock.Tick += (_, _) => Tick();

        var loaded = configStore.LoadDetailed();
        configBroken = loaded.Broken;
        config = loaded.Config;
        postProcessor = new TextPostProcessor(config.Dictionary);
        this.claudeRunner = claudeRunner ?? new ClaudeCommandRunner(() => config.Claude);
        this.engineFactory = engineFactory ?? new ElevenLabsSttEngineFactory(http);
        selectedSttMode = config.SttMode;
        hotkeysEnabled = config.Hotkeys.Enabled;
        isPinned = config.AlwaysOnTop;
        RefreshLanguages();

        this.capture.DataAvailable += OnAudioCaptured;
        this.capture.LevelChanged += OnLevelChanged;
        this.capture.Failed += OnCaptureFailed;
        this.editor.TextChanged += UpdateCounters;

        this.hotkeys.Triggered += OnHotkey;
        // Both ends of the hold are gated. A hold that began under the switch cannot outlive it -
        // the flip is refused while a command is starting or running - so a key-up that arrives
        // while off belongs to nothing, and letting it through would cut a mouse hold short.
        this.hotkeys.CommandKeyDown += () => Dispatcher.UIThread.Post(() => { if (HotkeysEnabled) _ = BeginCommandAsync(); });
        this.hotkeys.CommandKeyUp += () => Dispatcher.UIThread.Post(() => { if (HotkeysEnabled) _ = EndCommandAsync(); });
        this.hotkeys.RegistrationFailed += message => Dispatcher.UIThread.Post(() => Warn(hotkeyWarning = message));

        machine.StateChanged += (_, _) => Dispatcher.UIThread.Post(RefreshState);
    }

    public string TargetDirectory { get; }

    public ObservableCollection<AudioDeviceInfo> Devices { get; } = [];

    public ObservableCollection<CommandLogItem> CommandLog { get; } = [];

    /// <summary>The field that takes typed commands, and its "/" menu.</summary>
    public ComposerViewModel Composer { get; }

    public IReadOnlyList<SttMode> SttModes { get; } = [SttMode.Realtime, SttMode.Batch];

    public const string AutoLanguage = "auto";

    /// <summary>Auto plus the configured codes, plus whatever the config names that the list does not.</summary>
    public ObservableCollection<string> Languages { get; } = [];

    /// <summary>
    /// The transcription language for the next recording. A running websocket has its language
    /// already, so a change during a recording waits for the next session by construction.
    /// </summary>
    [ObservableProperty]
    private string? selectedLanguage;

    [ObservableProperty]
    private AudioDeviceInfo? selectedDevice;

    [ObservableProperty]
    private SttMode selectedSttMode;

    [ObservableProperty]
    private double level;

    [ObservableProperty]
    private string previewText = string.Empty;

    [ObservableProperty]
    private string statusMessage = string.Empty;

    [ObservableProperty]
    private bool isWarning;

    [ObservableProperty]
    private string documentPath = string.Empty;

    [ObservableProperty]
    private bool isRecording;

    [ObservableProperty]
    private bool isCommanding;

    private bool hotkeysEnabled;

    /// <summary>The edit the card over the text is about: the running one, or the last.</summary>
    [ObservableProperty]
    private CommandLogItem? currentEdit;

    [ObservableProperty]
    private bool isEditCardOpen;

    /// <summary>The card is on its way out; the bar in it shows how long there is left to undo.</summary>
    [ObservableProperty]
    private bool isEditCardExpiring;

    [ObservableProperty]
    private bool isHistoryOpen;

    [ObservableProperty]
    private bool messageIsFresh;

    [ObservableProperty]
    private bool justCopied;

    /// <summary>In front of all other windows, so it can float over the terminal it is feeding.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInFront))]
    private bool isPinned;

    /// <summary>
    /// The window is one row: Record, and where the text goes. For whoever has stopped reading it over. Where it
    /// stands, and that it was the last shape, is remembered with the window and not in the settings.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInFront), nameof(PressesEnter), nameof(HerdrButtonTooltip), nameof(RecordButtonTooltip))]
    private bool isZen;

    /// <summary>herdr is on this computer. Without it the window says nothing about it.</summary>
    [ObservableProperty]
    private bool hasHerdr;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HerdrButtonText), nameof(CanSendToHerdr))]
    private bool isSending;

    /// <summary>The first part of sending, when it was pressed during a take. The next take may begin in the second.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HerdrButtonText), nameof(ZenCopyButtonText))]
    private bool isAwaitingLastWords;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HerdrButtonText))]
    private bool justSent;

    /// <summary>What the taskbar button and Alt+Tab show. Recording has to be visible from other windows.</summary>
    [ObservableProperty]
    private string windowTitle = "mumblr";

    [ObservableProperty]
    private string updateVersion = string.Empty;

    /// <summary>What channel 1's backend is doing right now.</summary>
    [ObservableProperty]
    private string engineStatus = "idle";

    [ObservableProperty]
    private int characterCount;


    [ObservableProperty]
    private UpdateActivity updateActivity;

    [ObservableProperty]
    private int updateProgress;

    public bool HasUpdate => UpdateVersion.Length > 0;

    /// <summary>
    /// The running build, so a bug report can name the version it came from. MinVer writes the
    /// informational version, which says "0.1.2-alpha.0.7" for a build between tags where the
    /// assembly version would flatten that to a released-looking 0.1.2. The commit hash after the
    /// "+" is dropped: it belongs in a report, not in a menu.
    /// </summary>
    public string Version => RunningVersion;

    internal static string RunningVersion { get; } = ResolveVersion(
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3));

    internal static string ResolveVersion(string? informational, string? assemblyVersion)
    {
        if (string.IsNullOrWhiteSpace(informational))
            return string.IsNullOrWhiteSpace(assemblyVersion) ? "dev" : assemblyVersion;

        var plus = informational.IndexOf('+');
        return plus < 0 ? informational : informational[..plus];
    }

    public string MicrophoneTooltip =>
        $"{SelectedDevice?.Name ?? "No microphone picked"}\nmumblr records from this one only and never follows the Windows default.";

    /// <summary>Names the microphone, because its picker is not there while it matters most.</summary>
    public string TraceTooltip =>
        $"What the microphone hears: {SelectedDevice?.Name ?? "none"}\nFlat while you talk means it is the wrong one.";

    /// <summary>A take is running and the microphone is open.</summary>
    public bool IsListening => IsRecording && !stopRequested && !IsPausing;

    /// <summary>The microphone is closed for a command that waits for the last words, or has been called off while it did.</summary>
    private bool IsPausing => commandStarting && !capture.IsCapturing;

    /// <summary>The user is speaking a command: still their voice, so still their colour.</summary>
    public bool IsSpeakingCommand => activeCommand is { IsListening: true };

    /// <summary>For the one row of Zen mode, which is every band at once.</summary>
    public bool IsYourVoice => IsRecording || IsSpeakingCommand;

    public bool IsClaudeWorking => activeCommand is { IsWorking: true };

    /// <summary>A command is under way, at whatever point of it.</summary>
    public bool IsCommandActive => activeCommand is not null;

    public string CommandButtonText => IsSpeakingCommand ? "Release to run" : "Hold to speak";

    /// <summary>
    /// Gone while listening, not just covered: the button is wider then, the line would wrap behind the
    /// trace, and the whole band would grow under the finger.
    /// </summary>
    public string ComposerHint => IsSpeakingCommand ? string.Empty : "Tell Claude what to change, / for skills";

    /// <summary>Everything that depends on who has the floor.</summary>
    private void RefreshActivity()
    {
        OnPropertyChanged(nameof(IsListening));
        OnPropertyChanged(nameof(IsSpeakingCommand));
        OnPropertyChanged(nameof(IsYourVoice));
        OnPropertyChanged(nameof(IsClaudeWorking));
        OnPropertyChanged(nameof(IsCommandActive));
        OnPropertyChanged(nameof(CommandButtonText));
        OnPropertyChanged(nameof(ComposerHint));
        RefreshTextActions();
        RefreshLoss();
    }

    /// <summary>What can be done with the text as it is, and by whom it is being written.</summary>
    private void RefreshTextActions()
    {
        OnPropertyChanged(nameof(CanCopy));
        OnPropertyChanged(nameof(IsCopyNext));
        OnPropertyChanged(nameof(CanSendToHerdr));
        OnPropertyChanged(nameof(CanCopyAway));
        OnPropertyChanged(nameof(IsHandingOverNext));
        OnPropertyChanged(nameof(CanClear));
    }

    private void OnCurrentEditPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshZenNotice();
        if (e.PropertyName is nameof(CommandLogItem.IsListening) or nameof(CommandLogItem.IsWorking))
            RefreshActivity();
    }

    private static bool IsAutoLanguage(string? code) =>
        string.IsNullOrWhiteSpace(code) || string.Equals(code.Trim(), AutoLanguage, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The entry in the menu, and at the bottom while there is an update to have or on its way. Checking
    /// downloads the package as part of answering, and a self-contained build takes minutes of it on a
    /// slow line - during which this used to read the running version, so the only thing to do with
    /// the button was press it again.
    /// </summary>
    public string VersionButtonText => UpdateActivity switch
    {
        UpdateActivity.Checking => "Checking for updates\u2026",
        UpdateActivity.Downloading => $"Downloading {UpdateProgress}%",
        UpdateActivity.Installing => "Restarting\u2026",
        _ => !HasUpdate ? $"Check for updates (v{Version})"
            : updates.IsWayBack ? $"Go back to {UpdateVersion}"
            : $"Update to {UpdateVersion}",
    };

    /// <summary>The same in the footer, where it shares a line with everything else. The tooltip has the number.</summary>
    public string UpdateButtonText => UpdateActivity switch
    {
        UpdateActivity.Downloading => $"Update {UpdateProgress}%",
        UpdateActivity.Installing => VersionButtonText,
        _ => updates.IsWayBack ? $"Back to {UpdateVersion}" : "Update",
    };

    /// <summary>For the menu, worded like the switch for the hotkeys: what a click does.</summary>
    public string UpdateKindMenuText => GetsPreReleases ? "Switch to stable releases" : "Switch to pre-releases";

    public string UpdateKindTooltip => GetsPreReleases
        ? "You are offered pre-releases as well. After switching you get stable releases only, and on a pre-release the way back to the latest one."
        : "You are offered stable releases. Pre-releases are newer and less tested, and you can switch back.";

    private bool GetsPreReleases => config.Updates.PreReleases ?? updates.RunsPreRelease;

    /// <summary>
    /// Worth a place in the window: an update to install, or one on its way. A check that has found
    /// nothing yet is neither, and stays in the menu.
    /// </summary>
    public bool ShowsUpdate => HasUpdate || UpdateActivity is UpdateActivity.Downloading or UpdateActivity.Installing;

    public string VersionButtonTooltip => UpdateActivity switch
    {
        UpdateActivity.Checking => "Asking the release feed what is there",
        UpdateActivity.Downloading => "Downloading the update - it installs when you press the button afterwards",
        UpdateActivity.Installing => "Applying the update and restarting mumblr",
        _ => !HasUpdate ? "Check for updates"
            : updates.IsWayBack ? $"Install {UpdateVersion}, the latest stable release, and restart mumblr. Or stay until a newer one is out."
            : $"Install {UpdateVersion} and restart mumblr",
    };

    public bool HasPreview => PreviewText.Length > 0;

    /// <summary>
    /// The quiet line at the bottom: what just happened, and once that is old news, the file all of
    /// this lands in. A warning is never here - it stands in its own bar until something replaces it.
    /// </summary>
    public string FooterText => MessageIsFresh && !IsWarning && StatusMessage.Length > 0
        ? StatusMessage
        : Path.GetFileName(DocumentPath);

    public string FooterTooltip =>
        (FooterText == StatusMessage ? $"{StatusMessage}\n" : string.Empty)
        + $"Open {DocumentPath}\n{CharacterCount:N0} characters. Saved whenever you stop, copy or run a command.";

    /// <summary>What an empty page says. An empty page during a take is the one that needs explaining.</summary>
    public string PageHint => CharacterCount > 0 || HasPreview || IsCommanding
        ? string.Empty
        : !IsRecording
            ? "Press Record and think out loud."
            : IsPausing
                ? "Paused for a moment."
            : SessionIsLost
                ? "Recording, without the text for now."
            : SelectedSttMode == SttMode.Realtime
                ? "Listening. Your words appear here."
                : "Recording. The text arrives when you stop.";

    /// <summary>How long this take has been running. A recording is billed by the minute.</summary>
    public string RecordingTime => $"{(int)take.Elapsed.TotalMinutes}:{take.Elapsed.Seconds:00}";

    public bool CanRevert => standing.Count > 0 && machine.State != SessionState.Commanding;

    /// <summary>
    /// Something was said, nobody is writing, and the buffer is no longer what was said. Compared
    /// word by word: raw joins takes with a paragraph break and the buffer with a space, and that
    /// is not a difference anyone dictated.
    /// </summary>
    public bool CanRestoreRaw =>
        document is { RawText.Length: > 0 } && machine.State == SessionState.Idle && !SameWords(editor.Text, document.RawText);

    /// <summary>
    /// Word by word without splitting either string: this runs on every keystroke, through the
    /// binding, over the whole buffer.
    /// </summary>
    private static bool SameWords(string a, string b)
    {
        var (i, j) = (0, 0);

        while (true)
        {
            while (i < a.Length && char.IsWhiteSpace(a[i])) i++;
            while (j < b.Length && char.IsWhiteSpace(b[j])) j++;

            if (i == a.Length || j == b.Length)
                return i == a.Length && j == b.Length;

            while (i < a.Length && !char.IsWhiteSpace(a[i]))
            {
                if (j == b.Length || char.IsWhiteSpace(b[j]) || a[i] != b[j])
                    return false;

                i++;
                j++;
            }

            if (j < b.Length && !char.IsWhiteSpace(b[j]))
                return false;
        }
    }

    /// <summary>
    /// The kill switch for the global hotkeys. The window flips it through
    /// <see cref="ToggleHotkeysCommand"/>; there is deliberately no two-way binding, because a
    /// value refused inside its own change handler never reaches the control that wrote it.
    /// The refusal here is for every other caller and happens before the value changes.
    /// </summary>
    public bool HotkeysEnabled
    {
        get => hotkeysEnabled;
        set
        {
            if (hotkeysEnabled == value)
                return;

            if (!value && !CanToggleHotkeys && !suppressConfigSave)
            {
                WarnAboutCommand("Claude is still busy. Wait for it to finish, or cancel it.");
                return;
            }

            hotkeysEnabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HotkeyMenuText));

            if (suppressConfigSave)
                return;

            // Act first, persist second: this is a privacy control, and "off" has to mean off even
            // when the config file cannot be written. Every warning below outranks the confirmation.
            config.Hotkeys.Enabled = value;
            Inform(value ? "Hotkeys on." : "Hotkeys off. Nothing outside this window can start a recording.");
            ApplyHotkeys();
            SaveSetting(c => c.Hotkeys.Enabled = value);
        }
    }

    /// <summary>
    /// For the menu. While they are on, a button at the bottom says so too and is one click from off:
    /// a keyboard hook over the whole system should not run without being seen.
    /// </summary>
    public string HotkeyMenuText => HotkeysEnabled ? "Turn global hotkeys off" : "Turn global hotkeys on";

    /// <summary>Names the chords even while they are off - a fresh install starts there, and nothing else in the window says what they are.</summary>
    public string HotkeySwitchTooltip =>
        $"""
         These keys work while another window has focus:
         {config.Hotkeys.ToggleRecording}  record and stop
         hold {config.Hotkeys.CommandHoldKey}  tell Claude
         {config.Hotkeys.Copy}  copy
         {config.Hotkeys.RevertCommand}  undo the last edit
         While they are off, nothing outside this window can start a recording.
         """;

    /// <summary>Unhooking under a live hold would swallow its key-up; see <see cref="CommandStarting"/>.</summary>
    public bool CanToggleHotkeys => !IsCommanding && !commandStarting;

    [RelayCommand(CanExecute = nameof(CanToggleHotkeys))]
    private void ToggleHotkeys() => HotkeysEnabled = !HotkeysEnabled;

    /// <summary>
    /// The end of a take has a wait in it, for the last words, and a button that says nothing during it gets
    /// pressed again. The beginning has none: the microphone is open before the connection is.
    /// </summary>
    public string RecordButtonText => IsRecording
        ? stopRequested ? "Stopping" : "Stop"
        : "Record";

    public string RecordButtonTooltip => IsRecording
        ? "Stop the recording. The text stays in the buffer and in the file - copy it when you are done."
              + Chord(config.Hotkeys.ToggleRecording)
        : (IsZen ? "Start dictating." : "Start dictating. Text is appended where the caret is now, and the editor locks until you stop.")
              + Chord(config.Hotkeys.ToggleRecording);

    public string CommandButtonTooltip =>
        "Hold, say what to change - \"delete the last sentence\", \"clean this up\" - then release. "
        + "What you say here is an order for Claude and does not land in the text."
        + Chord(config.Hotkeys.CommandHoldKey, "hold ");

    public string CopyButtonText => JustCopied ? "Copied" : "Copy";

    public bool CanCopy => CharacterCount > 0 && !IsCommanding;

    /// <summary>
    /// There is a text and nobody is writing: taking it along is what comes next, and of the two
    /// large buttons Copy is the one that stands out. Before that it is Record.
    /// </summary>
    public bool IsCopyNext => CanCopy && !IsRecording;

    public string CopyButtonTooltip =>
        (CopiesNote ? "Copy the whole text, with the dictation note in front." : "Copy the whole text.")
        + Chord(config.Hotkeys.Copy);

    /// <summary>
    /// Two waits, and Enter over there does something only after the second one. Until the last words are back
    /// nothing is on its way yet.
    /// </summary>
    public string HerdrButtonText => IsSending
        ? IsAwaitingLastWords ? "Writing\u2026" : "Sending\u2026"
        : JustSent ? "Sent" : "To herdr";

    /// <summary>During a take as well: it is how one ends that was meant for the terminal from the start.</summary>
    public bool CanSendToHerdr => (IsRecording || CharacterCount > 0) && !IsCommandActive && !IsCommanding && !IsSending;

    public string HerdrButtonTooltip =>
        (IsRecording ? "Stop, and put the whole text" : "Put the whole text")
        + " into the pane you are looking at in herdr"
        + (CopiesNote ? ", with the dictation note in front" : string.Empty)
        + (PressesEnter
            ? ", and press Enter there. The agent gets it as it was heard."
            : ", clear the page and go there. The text stays in the input until you press Enter.");

    /// <summary>To herdr sends the words off as well. Said on the button, because it cannot be taken back.</summary>
    public bool PressesEnter => IsZen && config.Zen.PressEnter;

    /// <summary>In Zen mode the text goes from the take right to where it is meant for, so that is next during one.</summary>
    public bool IsHandingOverNext => IsRecording || IsCopyNext;

    public bool CanCopyAway => (IsRecording || CanCopy) && !IsCommandActive;

    public string ZenCopyButtonText => IsAwaitingLastWords ? "Writing\u2026" : CopyButtonText;

    public string ZenCopyButtonTooltip =>
        (IsRecording ? "Stop, and copy the whole text" : "Copy the whole text")
        + (CopiesNote ? ", with the dictation note in front" : string.Empty) + ". The page is empty again afterwards.";

    /// <summary>The title and the picker are not in there, so this is where to see which window and which microphone it is.</summary>
    public string ZenGripTooltip => $"{Folder}\n{SelectedDevice?.Name ?? "No microphone picked"}\nDrag to move";

    public bool IsInFront => IsPinned || IsZen;

    /// <summary>
    /// Zen mode has no bar and no footer. What would be missed there stands in a card beside the row: what needs
    /// the user, and what was asked for and did not happen. That something did is on the buttons.
    /// </summary>
    public string ZenNotice =>
        IsWarning ? StatusMessage
        : FailedEdit is { } failed ? failed.Headline
        : MessageIsFresh && messageIsAMiss ? StatusMessage
        : string.Empty;

    public bool HasZenMessage => ZenNotice.Length > 0;

    public bool HasZenNotice => IsZen && (HasZenMessage || ShowsLoss);

    public bool ZenNoticeNeedsYou => IsWarning || FailedEdit is not null;

    private CommandLogItem? FailedEdit => IsEditCardOpen && CurrentEdit is { IsFailed: true } edit ? edit : null;

    private void RefreshZenNotice()
    {
        OnPropertyChanged(nameof(ZenNotice));
        OnPropertyChanged(nameof(ZenNoticeNeedsYou));
        OnPropertyChanged(nameof(HasZenMessage));
        OnPropertyChanged(nameof(HasZenNotice));
    }

    partial void OnIsEditCardOpenChanged(bool value) => RefreshZenNotice();

    public string PinTooltip => IsPinned ? "In front of other windows. Click to let them cover it." : "Keep this window in front of all others";

    /// <summary>There is a page to clear, and nobody is writing on it.</summary>
    public bool CanClear => CharacterCount > 0 && machine.State == SessionState.Idle && activeCommand is null;

    /// <summary>Whether Copy tells the reader that this was spoken. The switch under the Copy button.</summary>
    public bool CopiesNote
    {
        get => config.Copy.SpeechToTextNote;
        set
        {
            if (config.Copy.SpeechToTextNote == value)
                return;

            SaveSetting(c => c.Copy.SpeechToTextNote = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(CopyButtonTooltip));
            OnPropertyChanged(nameof(HerdrButtonTooltip));
            OnPropertyChanged(nameof(ZenCopyButtonTooltip));
        }
    }

    public string CopyNoteTooltip => $"This line goes in front of the text when it leaves the window:\n\u201C{config.Copy.ResolveNote()}\u201D\nYour own wording goes into the settings.";

    /// <summary>Names the chord only while it is actually registered, so the tip never lies.</summary>
    private string Chord(string chord, string verb = "") =>
        hotkeysActive && !string.IsNullOrWhiteSpace(chord) ? $"  ({verb}{chord})" : string.Empty;

    private void RefreshButtonTooltips()
    {
        OnPropertyChanged(nameof(RecordButtonTooltip));
        OnPropertyChanged(nameof(CommandButtonTooltip));
        OnPropertyChanged(nameof(CopyButtonTooltip));
    }

    /// <summary>Creates the dictation file and brings up devices and hotkeys.</summary>
    public void Initialize()
    {
        document = DictationDocument.Create(TargetDirectory);
        DocumentPath = document.MarkdownPath;
        claim = DictationClaim.TryTake(DocumentPath);

        RefreshDevices();
        ApplyHotkeys();
        RefreshState();

        UpdateCounters();

        if (configBroken)
            Warn("The settings file could not be read, so mumblr runs on defaults. " + FixTheFile);
        else if (ApiKeyProvider.TryGet() is null)
            Warn($"No API key. Set {ApiKeyProvider.PrimaryVariable} (or {ApiKeyProvider.FallbackVariable}) and restart.");
        else if (!IsWarning)
            // A device warning from RefreshDevices matters more than the file name, which the
            // window shows anyway.
            Inform($"Writing to {Path.GetFileName(document.MarkdownPath)}");

        suppressConfigSave = false;

        configWatcher = fileWatcherFactory(
            Path.GetDirectoryName(configStore.ConfigPath) ?? string.Empty,
            Path.GetFileName(configStore.ConfigPath),
            () => Dispatcher.UIThread.Post(OnConfigFileChanged));

        _ = CheckForUpdatesAsync();
        HerdrSearch = LookForHerdrAsync();
        MissingSearch = LookForMissingAsync();
    }

    /// <summary>For the tests, which have to know that the answer is in.</summary>
    internal Task HerdrSearch { get; private set; } = Task.CompletedTask;

    private async Task LookForHerdrAsync() => HasHerdr = await Task.Run(herdr.IsInstalled);

    /// <summary>
    /// The shared config.json changed on disk - another window picked a microphone, or the file was
    /// edited while this window was open. Public because the watcher is deliberately thin: it says
    /// "something happened", and every decision about what that is worth lives here.
    /// </summary>
    public void OnConfigFileChanged()
    {
        // An event already in flight when the window closed. Dispose clears this, and the work
        // below reaches the hotkey service, which by then is gone.
        if (configWatcher is null)
            return;

        // Our own saves raise the same events, and one write raises several.
        if (!configStore.ChangedOnDisk())
            return;

        // Nobody asked for this reload, so it waits for a quiet moment. Applying it would restart
        // the hotkey service under a running hold and swap the microphone and the STT mode under a
        // take that is already recording with the old ones.
        if (IsBusy)
        {
            configReloadPending = true;
            return;
        }

        configReloadPending = true;
        if (ApplyPendingConfigReload() && !IsWarning)
            Inform("The settings file changed and was reloaded.");
    }

    private const string FixTheFile = "Fix it and save it; until then nothing you change here is kept.";

    /// <summary>
    /// Applies a reload that was waiting for the session to come to rest. True when it went in: the
    /// caller is in the middle of saying something of its own, and phrases both. A file that cannot be
    /// read is said here, whoever asked, because the user believes it has taken effect.
    /// </summary>
    private bool ApplyPendingConfigReload()
    {
        // Posted by the last setting somebody changed, it may arrive when the window has gone.
        if (!configReloadPending || IsBusy || isClosing)
            return false;

        if (LoadConfigFromDisk())
            return true;

        Warn("The settings file changed but could not be read, so nothing was applied. " + FixTheFile);
        return false;
    }

    /// <summary>
    /// Anything that a reload must not land in the middle of. The two that are easy to miss are the
    /// ones the machine does not know about: a recording still connecting, and a command that is still
    /// waiting for channel 1 while its key is physically held down. Reloading there reinstalls the
    /// keyboard hook underneath it and the key-up is never seen.
    /// </summary>
    private bool IsBusy => machine.State != SessionState.Idle || recordingStart is not null || activeCommand is not null;

    /// <summary>One at a time, so that what the service holds is always what the last one found.</summary>
    private readonly SemaphoreSlim updateCheck = new(1, 1);

    private CancellationTokenSource? updateCheckCancellation;

    /// <summary>
    /// Null when a later check took over, which happens when the kind of release is switched while
    /// this one is still looking. That one has the answer.
    /// </summary>
    private async Task<UpdateService.UpdateCheck?> CheckForUpdatesAsync()
    {
        updateCheckCancellation?.Cancel();
        var cancellation = updateCheckCancellation = new CancellationTokenSource();

        await updateCheck.WaitAsync();
        try
        {
            if (cancellation.IsCancellationRequested)
                return null;

            // What was found before may be of the other kind.
            UpdateVersion = string.Empty;
            UpdateActivity = UpdateActivity.Checking;
            UpdateProgress = 0;

            var outcome = await updates.CheckAsync(
                GetsPreReleases, percent => ReportDownloadProgress(percent, cancellation.Token), cancellation.Token);

            if (cancellation.IsCancellationRequested)
                return null;

            if (outcome == UpdateService.UpdateCheck.Available && updates.AvailableVersion is { } version)
                UpdateVersion = version;

            return outcome;
        }
        finally
        {
            if (!cancellation.IsCancellationRequested)
                UpdateActivity = UpdateActivity.None;

            updateCheck.Release();
        }
    }

    /// <summary>
    /// Raised from whichever thread is doing the downloading. Ignored once the run is over, so a
    /// callback still in flight cannot leave the button reading "downloading 100%" forever.
    /// </summary>
    private void ReportDownloadProgress(int percent, CancellationToken cancelled) => Dispatcher.UIThread.Post(() =>
    {
        if (cancelled.IsCancellationRequested || UpdateActivity is not (UpdateActivity.Checking or UpdateActivity.Downloading))
            return;

        UpdateActivity = UpdateActivity.Downloading;
        UpdateProgress = Math.Clamp(percent, 0, 100);
    });

    partial void OnUpdateVersionChanged(string value)
    {
        OnPropertyChanged(nameof(HasUpdate));
        RefreshVersionButton();
    }

    partial void OnUpdateActivityChanged(UpdateActivity value) => RefreshVersionButton();

    partial void OnUpdateProgressChanged(int value) => RefreshVersionButton();

    private void RefreshVersionButton()
    {
        OnPropertyChanged(nameof(VersionButtonText));
        OnPropertyChanged(nameof(UpdateButtonText));
        OnPropertyChanged(nameof(VersionButtonTooltip));
        OnPropertyChanged(nameof(ShowsUpdate));
    }

    /// <summary>The version button is the update button once there is something to install.</summary>
    [RelayCommand]
    private async Task UseVersionButtonAsync()
    {
        // The command disables the button while it runs, but the install path below is synchronous
        // and the restart takes a moment: a second press in there would flush and stop the capture
        // all over again, underneath a process that is on its way out.
        if (UpdateActivity != UpdateActivity.None)
            return;

        if (HasUpdate)
        {
            // A restart does not wait for Claude's edit, nor for the last words of a take.
            if (IsBusy)
            {
                WarnAboutCommand("Stop the recording or wait for Claude, then update.");
                return;
            }

            if (updates.OtherWindowsAreOpen)
            {
                Warn("Another mumblr window is open, and the update would close it. Close it yourself, then update.");
                return;
            }

            UpdateActivity = UpdateActivity.Installing;
            InstallUpdate();
            return;
        }

        ClearMessage();
        await CheckAndReportAsync();
    }

    /// <summary>
    /// Stable releases or pre-releases too. It looks at once, because the answer is the reason for the
    /// click. Allowed while a check runs: the one at every start may be minutes into a download, and it
    /// is of the kind that is not wanted any more.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SwitchUpdateKindAsync()
    {
        if (UpdateActivity == UpdateActivity.Installing)
            return;

        var preReleases = !GetsPreReleases;
        config.Updates.PreReleases = preReleases;
        RefreshUpdateKind();
        ClearMessage();
        SaveSetting(c => c.Updates.PreReleases = preReleases);

        await CheckAndReportAsync();
    }

    private void RefreshUpdateKind()
    {
        OnPropertyChanged(nameof(UpdateKindMenuText));
        OnPropertyChanged(nameof(UpdateKindTooltip));
    }

    /// <summary>
    /// The caller has taken down what was standing before the click. A warning that is up now came with it
    /// or, minutes into a download, from a recording: newer than the question, and worth more than the
    /// answer. An update still gets its button.
    /// </summary>
    private async Task CheckAndReportAsync()
    {
        if (!IsWarning)
            Inform("Checking for updates...");

        var outcome = await CheckForUpdatesAsync();
        if (outcome is null || IsWarning)
            return;

        switch (outcome)
        {
            case UpdateService.UpdateCheck.Available when updates.IsWayBack:
                Inform($"{UpdateVersion} is the latest stable release.");
                break;
            case UpdateService.UpdateCheck.Available:
                Inform($"Update {UpdateVersion} downloaded - press \u201CUpdate\u201D to install it and restart.");
                break;
            case UpdateService.UpdateCheck.UpToDate:
                Inform(GetsPreReleases
                    ? $"v{Version} is the latest build, pre-releases included."
                    : $"v{Version} is the latest build.");
                break;
            case UpdateService.UpdateCheck.NotInstalled:
                Inform("This build updates by replacing the folder, not from inside the app.");
                break;
            case UpdateService.UpdateCheck.NoReleases:
                // Silence here would read as "you have the newest", which is the one thing it
                // certainly does not mean.
                Warn("No release to update to was found. Check the releases page.");
                break;
            default:
                // Saying "up to date" here would be a claim the app never actually checked.
                Warn("Could not reach the release feed. Check the releases page manually.");
                break;
        }
    }

    [RelayCommand]
    private void OpenProjectPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo(UpdateService.ProjectUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Warn($"Could not open the project page: {ex.Message}");
        }
    }

    [RelayCommand]
    private void InstallUpdate()
    {
        // It is paid for, and the restart would throw it away. What is only missing can be fetched afterwards too.
        if (IsTranscribingAgain || IsFetching)
        {
            UpdateActivity = UpdateActivity.None;
            WarnAboutCommand(WaitForTheText);
            return;
        }

        try
        {
            Flush();
        }
        catch (Exception ex)
        {
            // Restarting now would leave the text nowhere.
            UpdateActivity = UpdateActivity.None;
            Warn($"Not updated, because the dictation file could not be written: {ex.Message}");
            return;
        }

        capture.Stop();

        // Unset follows what is running, and that is about to be the stable release that ends the round.
        // Whoever installed a pre-release has not asked to leave them.
        if (config.Updates.PreReleases is null && updates.RunsPreRelease)
        {
            config.Updates.PreReleases = true;
            SaveSetting(c => c.Updates.PreReleases = true);
        }

        // The restart ends the process without Shutdown, and the next one begins a file of its own.
        var discarded = DiscardEmptyPage();

        var problem = "The downloaded update is gone.";
        try
        {
            if (updates.ApplyAndRestart(TargetDirectory))
                return;
        }
        catch (Exception ex)
        {
            problem = $"The update could not be installed: {ex.Message}";
        }

        // This window stays after all.
        if (discarded)
            TryFlush();

        // Nothing downloaded to apply: a check that failed since dropped what this was holding.
        // Returning quietly here is exactly the button that does nothing when pressed.
        UpdateActivity = UpdateActivity.None;
        UpdateVersion = string.Empty;
        Warn($"{AsSentence(problem)} Check for updates again.");
    }

    /// <summary>
    /// Hold-to-talk from the UI, for when the global hook is not an option. The button is never
    /// disabled: a control that switches to disabled on its own press may never raise the
    /// matching release, which would strand the session in Commanding. The press is refused here
    /// instead, where refusing costs nothing.
    /// </summary>
    public void PressCommandButton() => _ = BeginCommandAsync();

    public void ReleaseCommandButton() => _ = EndCommandAsync();

    // ---------------------------------------------------------------- channel 1

    /// <summary>A double click is one press. Nobody has said anything by then, so there is nothing to stop.</summary>
    internal TimeSpan DoubleClick { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>Both at once: the first press is still connecting when the second one stops it again.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ToggleRecordingAsync()
    {
        if (recordingStart is not null && take.Elapsed < DoubleClick)
            return;

        if (machine.State == SessionState.Recording)
            await StopRecordingAsync();
        else
            await StartRecordingAsync();
    }

    private async Task StartRecordingAsync()
    {
        if (!machine.CanStartRecording || document is null)
            return;

        if (SelectedDevice is null)
        {
            Warn("Pick a microphone first - mumblr never falls back to the Windows default device.");
            return;
        }

        if (ApiKeyProvider.TryGet() is null)
        {
            Warn($"No API key. Set {ApiKeyProvider.PrimaryVariable} and restart.");
            return;
        }

        // Pressed again while it is still connecting. The first press stands.
        if (recordingStart is not null || activeCommand is not null)
            return;

        try
        {
            recordingStart = OpenRecordingAsync(document, SelectedDevice);
            await recordingStart;
        }
        finally
        {
            recordingStart = null;
            RefreshLoss();
        }

        // It did not come up, and something has been waiting for that.
        PutBack();

        // Nothing came of it, and a change to the settings file may have been waiting for it.
        if (ApplyPendingConfigReload() && !IsWarning)
            Inform("The settings file changed and was reloaded.");
    }

    private async Task OpenRecordingAsync(DictationDocument document, AudioDeviceInfo device)
    {
        recordingFailure = null;
        takes++;
        stopRequested = false;
        CloseEditCard();
        IsHistoryOpen = false;
        document.BeginTake();

        try
        {
            // The insert marker is taken once, at record start; committed segments go there, not to
            // wherever the caret happens to be later.
            insertOffset = Math.Clamp(editor.CaretOffset, 0, editor.Text.Length);

            lock (wavGate)
                wavWriter ??= OpenWav(document.WavPath);

            // The microphone before the connection: whoever has pressed Record is talking, and connecting can
            // take seconds, or not come to an end at all.
            PrepareEngine();
            capture.Start(device.Id);
            NoteWhatIsMissing(session);
            machine.TryStartRecording();
            take.Restart();
            RefreshState();
            ClearMessage();

            await ConnectEngineAsync();
        }
        catch (Exception ex)
        {
            Warn($"The recording could not start: {ex.Message}");
            await SafeStopEngineAsync();
            EndSession();
            if (!capturingCommandClip)
                capture.Stop();
            EngineStatus = "idle";
        }
    }

    private async Task StopRecordingAsync()
    {
        if (!machine.CanStopRecording)
            return;

        // Claimed before the await: a command that was already pausing this recording gets to
        // Commanding first, and the stop then has nowhere to land.
        stopRequested = true;
        OnPropertyChanged(nameof(RecordButtonText));
        OnPropertyChanged(nameof(IsListening));

        // Not under a command that is being spoken into it.
        if (!capturingCommandClip)
        {
            capture.Stop();
            Level = 0;
        }

        PreviewText = string.Empty;
        RefreshLoss();

        await engineConnecting;
        await SafeStopEngineAsync();
        DrainSegments();
        EndSession();

        // A command got in. It was pressed deliberately, so it runs - and FinishCommandAsync ends
        // the take afterwards instead of resuming it. Both presses are honoured that way; saying
        // "Stopped." here, over a command that is only starting, would honour neither.
        if (machine.State == SessionState.Commanding)
            return;

        // Somebody already finished this stop while the backend was closing - a command that
        // failed to start takes that route - and the session has moved on since. Without this the
        // stop would be completed twice, and a second recording started in the meantime would be
        // torn out from under itself: the machine would go to Idle while this method's capture.Stop
        // and SafeStopEngineAsync, both from before the await, had only ever touched the old ones.
        if (!stopRequested)
            return;

        CompleteStop();
    }

    /// <summary>
    /// Ends the take: out of Recording, buffer to disk, and a word about how it went. Reached
    /// straight from Stop, or from FinishCommandAsync when a command overtook one.
    /// </summary>
    private void CompleteStop()
    {
        stopRequested = false;

        machine.TryStopRecording();
        RefreshState();

        TryFlush();

        // Stop deliberately leaves the clipboard alone. A take is rarely one recording: you stop,
        // think, record again, and run a command over the result. Copying on every stop would
        // overwrite whatever you were holding, over and over, with a version you did not ask for.
        // Copy is a button and a hotkey, used once, when the text is actually done.

        // IsWarning cannot carry this: Copy, Revert and Reload all call Inform and are reachable
        // in the middle of a take, so a Ctrl+Alt+C forty seconds after a refused session would
        // erase the only trace of it. This latch is set by the failure paths of this recording
        // and cleared when the next one starts, by nothing else.
        // A reload that has been waiting for this moment goes in before the status line is written:
        // it may have a warning of its own, and that one stands.
        var reloaded = ApplyPendingConfigReload();

        // What can be fetched again has a notice of its own, and it has more to say now than during the take.
        if (LossCoversFailure)
        {
            lossDismissed = false;
            RefreshLoss();
        }
        else if (recordingFailure is { Length: > 0 })
            Warn($"{recordingFailure} - stopped.");
        else if (!IsWarning)
        {
            // The red band is gone; a line saying that the recording stopped would only repeat it.
            if (reloaded)
                Inform("The settings file changed and was reloaded.");
            else
                ClearMessage();
        }
    }

    /// <summary>Takes what the microphone hears from now on, and sends it as soon as there is a connection.</summary>
    private void PrepareEngine()
    {
        var prepared = engineFactory.Create(SelectedSttMode);
        var begun = BeginSession();

        prepared.SegmentCommitted += OnSegmentCommitted;
        prepared.PartialTranscript += OnPartialTranscript;
        prepared.Failed += begun.OnFailed;
        engine = prepared;
    }

    /// <summary>A line on which nobody answers is no better than none, and until then nothing is said about it.</summary>
    internal TimeSpan ConnectWithin { get; set; } = TimeSpan.FromSeconds(10);

    private Task ConnectEngineAsync() => engineConnecting = ConnectAsync();

    /// <summary>Does not throw. Where speech-to-text cannot be reached the recording goes on without it.</summary>
    private async Task ConnectAsync()
    {
        if (engine is not { } started)
            return;

        var its = session;
        using var limit = new CancellationTokenSource(ConnectWithin);
        EngineStatus = "connecting";

        try
        {
            await started.StartAsync(SttSessionOptionsFactory.ForRecording(config, SelectedSttMode), limit.Token);

            // Realtime returns from StartAsync once the websocket is up, so "connected" is a fact
            // rather than a guess. Batch holds the audio locally until stop, and says so.
            if (ReferenceEquals(engine, started))
                EngineStatus = SelectedSttMode == SttMode.Realtime ? "connected" : "buffering";
        }
        catch (Exception) when (!ReferenceEquals(engine, started))
        {
            // The window is closing.
        }
        catch (Exception ex)
        {
            engine = null;
            EngineStatus = "error";
            LoseSession(its, limit.IsCancellationRequested ? "ElevenLabs does not answer" : ex.Message);
            await started.DisposeAsync();
        }
    }

    /// <summary>
    /// Closes the backend and waits for its last words. Called again while it is still closing, it is
    /// the same wait: a command typed right after Stop would otherwise edit a file that the end of the
    /// dictation has not reached yet, and overwrite it when it does.
    /// </summary>
    private Task SafeStopEngineAsync()
    {
        if (engine is { } current)
        {
            engine = null;
            engineClosing = CloseEngineAsync(current, session);
        }

        return engineClosing;
    }

    private async Task CloseEngineAsync(ISttEngine current, SttSession? its)
    {
        try
        {
            engineStop = current.StopAsync();
            await engineStop;
            EngineStatus = "idle";

            // The backend says so from a thread of its own, and that is still in the queue. Whoever waits for this
            // decides right afterwards whether the text may leave.
            if (its?.Reported is { } reported)
                LoseSession(its, reported);
        }
        catch (Exception ex)
        {
            // Batch raises its failures here and nowhere else, so clearing the status before this
            // await meant the batch backend could never show one.
            EngineStatus = "error";
            LoseSession(its, $"Transcription failed: {ex.Message}");
        }
        finally
        {
            current.SegmentCommitted -= OnSegmentCommitted;
            current.PartialTranscript -= OnPartialTranscript;
            current.Failed -= its?.OnFailed;
            await current.DisposeAsync();
        }
    }

    private void OnAudioCaptured(ReadOnlyMemory<byte> pcm)
    {
        if (capturingCommandClip)
        {
            // Same gate discipline as the WAV writer below: the capture thread writes here while
            // the UI thread reads the clip out and disposes it.
            lock (clipGate)
                commandClip?.Write(pcm.Span);

            return;
        }

        WriteWav(pcm.Span);

        var (current, its) = (engine, session);
        if (current is not null)
            _ = PushAsync(current, its, pcm);
    }

    private async Task PushAsync(ISttEngine target, SttSession? its, ReadOnlyMemory<byte> pcm)
    {
        try
        {
            await target.PushAudioAsync(pcm);
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() => LoseSession(its, $"Audio upload failed: {ex.Message}"));
        }
    }

    private void OnSegmentCommitted(string text)
    {
        pendingSegments.Enqueue(text);
        Dispatcher.UIThread.Post(DrainSegments);
    }

    private void OnPartialTranscript(string text) => Dispatcher.UIThread.Post(() => PreviewText = text);

    private void OnEngineFailed(SttSession its, Exception ex)
    {
        its.Reported ??= ex.Message;
        Dispatcher.UIThread.Post(() =>
        {
            if (engine is not null)
                EngineStatus = "error";

            LoseSession(its, ex.Message);
        });
    }

    /// <summary>Cheap facts about the buffer, which is the only source that can change.</summary>
    private void UpdateCounters()
    {
        CharacterCount = editor.Text.Length;
        OnPropertyChanged(nameof(PageHint));
        OnPropertyChanged(nameof(FooterTooltip));
        OnPropertyChanged(nameof(CanRestoreRaw));
        OnPropertyChanged(nameof(ShowsHistory));
        RefreshTextActions();
    }

    /// <summary>
    /// The failure that belongs to the recording currently running, if any. Cleared when a
    /// recording starts and by nothing else, so no unrelated status message can lose it.
    /// </summary>
    private void FailRecording(string message)
    {
        recordingFailure = message;
        Warn(message);
    }

    private void OnLevelChanged(float rms) =>
        Dispatcher.UIThread.Post(() => Level = Math.Clamp(rms * 4.0, 0, 1));

    private void OnCaptureFailed(Exception ex) =>
        Dispatcher.UIThread.Post(() =>
        {
            FailRecording($"Microphone stopped: {ex.Message}");
            RefreshLoss();
        });

    /// <summary>Appends every committed segment at the insert marker, in order.</summary>
    private void DrainSegments()
    {
        while (pendingSegments.TryDequeue(out var raw))
        {
            var text = postProcessor.Apply(raw).Trim();
            if (text.Length == 0)
                continue;

            var offset = Math.Clamp(insertOffset, 0, editor.Text.Length);
            var chunk = Separated(text, offset);

            editor.Insert(offset, chunk);
            insertOffset = offset + chunk.Length;
            if (session is { } speaking)
                speaking.Page.Written += chunk;

            foreach (var item in standing)
                item.SaidSince.Add(text);

            // After the buffer, never before it: a raw file that cannot be written must not cost
            // the dictation a segment, and a throw here would drop every later one in the queue.
            try
            {
                document?.AppendRaw(text);
            }
            catch (Exception ex)
            {
                // Through the latch, not straight to the status line: informing at the end of the
                // recording would otherwise erase the only trace that raw is now incomplete.
                FailRecording($"The raw dictation file could not be written: {ex.Message}");
                if (session is { } unwritten)
                    KeepInMind(unwritten);
            }
        }

        PreviewText = string.Empty;
        OnPropertyChanged(nameof(CanRestoreRaw));
        UpdateCounters();
    }

    /// <summary>With a space in front where the text before it does not end in one.</summary>
    private string Separated(string text, int offset) =>
        offset > 0 && !char.IsWhiteSpace(editor.Text[offset - 1]) ? " " + text : text;

    /// <summary>
    /// The words still being decided on, shown where they are going to land. Drawn by the editor
    /// and never part of its document: a partial changes under the reader until it is committed.
    /// </summary>
    partial void OnPreviewTextChanged(string value)
    {
        var offset = Math.Clamp(insertOffset, 0, editor.Text.Length);
        editor.ShowPartial(offset, value.Length == 0 ? string.Empty : Separated(value, offset));

        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(PageHint));
    }

    // ---------------------------------------------------------------- channel 2

    /// <summary>
    /// A command exists from here on: it has its card, it can be cancelled, and no second one gets in.
    /// Null when there already is one. No await in here, so two sources cannot both pass.
    /// </summary>
    private CommandLogItem? ClaimCommand(CommandStatus first)
    {
        if (!machine.CanStartCommand || document is null || activeCommand is not null)
            return null;

        commandCancellation = new CancellationTokenSource();
        activeCommand = new CommandLogItem { Status = first };
        CommandLog.Insert(0, activeCommand);

        CurrentEdit = activeCommand;
        IsEditCardExpiring = false;
        editCardExpiry.Stop();
        IsEditCardOpen = true;

        RefreshActivity();
        return activeCommand;
    }

    /// <summary>
    /// Pauses channel 1 and hands the floor to the command. Stopping a realtime backend waits for the
    /// last segment or five seconds.
    /// </summary>
    /// <param name="keepMicrophone">A spoken command goes on with the microphone the recording had open.</param>
    private async Task PauseForCommandAsync(bool keepMicrophone)
    {
        CommandStarting = true;

        try
        {
            if (machine.State == SessionState.Recording && !keepMicrophone)
            {
                capture.Stop();
                Level = 0;
                RefreshPause();
            }

            if (recordingStart is { } starting)
                await starting;

            if (machine.State == SessionState.Recording)
            {
                // Its text has to be in the file before Claude reads it.
                await engineConnecting;
                await SafeStopEngineAsync();
                DrainSegments();
                EndSession();
            }

            PreviewText = string.Empty;
            machine.TryStartCommand();
            RefreshState();
        }
        finally
        {
            CommandStarting = false;
        }
    }

    private async Task BeginCommandAsync()
    {
        if (!machine.CanStartCommand || document is null || activeCommand is not null)
            return;

        // Only a spoken command needs a microphone. A typed one runs without one.
        if (SelectedDevice is not { } device)
        {
            Warn("Pick a microphone first.");
            return;
        }

        if (ClaimCommand(CommandStatus.Recording) is not { } entry)
            return;

        spokenCommand = entry;
        commandReleasedEarly = false;

        // From this moment on, not from when the recording has been paused: that can take seconds, and
        // the words are being said now.
        lock (clipGate)
            commandClip = new MemoryStream();
        capturingCommandClip = true;

        try
        {
            if (!capture.IsCapturing)
                capture.Start(device.Id);

            await PauseForCommandAsync(keepMicrophone: true);

            if (commandCancellation is { IsCancellationRequested: true })
            {
                capture.Stop();
                await AbandonCommandAsync(entry);
                return;
            }

            // The hold ended during the pause, when there was nothing to hand the clip to yet.
            if (commandReleasedEarly)
            {
                commandReleasedEarly = false;
                await EndCommandAsync();
            }
        }
        catch (Exception ex)
        {
            capturingCommandClip = false;
            FailCommand($"Microphone unavailable: {ex.Message}");
        }
    }

    private async Task EndCommandAsync()
    {
        if (spokenCommand is null || activeCommand is null || document is null)
            return;

        if (commandStarting)
        {
            // The hold ended while channel 1 is still being paused. What was said in it is in the clip;
            // BeginCommandAsync goes on with it when the pause is over.
            commandReleasedEarly = true;
            capturingCommandClip = false;
            capture.Stop();
            Level = 0;
            activeCommand.Status = CommandStatus.Transcribing;
            return;
        }

        var entry = activeCommand;
        spokenCommand = null;
        capturingCommandClip = false;
        capture.Stop();
        Level = 0;

        MemoryStream? clip;
        lock (clipGate)
        {
            clip = commandClip;
            commandClip = null;
        }

        if (clip is null || clip.Length == 0)
        {
            FailCommand("Nothing was recorded. Hold the button for as long as you speak.");
            return;
        }

        var cancellation = commandCancellation?.Token ?? CancellationToken.None;
        entry.Status = CommandStatus.Transcribing;

        string commandText;
        try
        {
            var transcriber = engineFactory.CreateClipTranscriber();
            commandText = await transcriber.TranscribeAsync(
                clip.ToArray(), SttSessionOptionsFactory.ForCommandClip(config), cancellation);
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        {
            await AbandonCommandAsync(entry);
            return;
        }
        catch (Exception ex)
        {
            FailCommand($"Your command could not be transcribed: {ex.Message}");
            return;
        }
        finally
        {
            lock (clipGate)
                clip.Dispose();
        }

        commandText = postProcessor.Apply(commandText).Trim();
        if (commandText.Length == 0)
        {
            FailCommand("No words were heard in that command.");
            return;
        }

        await RunCommandAsync(entry, commandText, commandText);
    }

    /// <summary>
    /// The other half both sources share: snapshot, hand the text to <c>claude -p</c>, reload the
    /// file it edited. A typed command differs from a spoken one only in where the text came
    /// from, so everything after that point is identical by construction.
    /// </summary>
    /// <param name="commandText">What the user said or typed; the history and the undo name it.</param>
    /// <param name="instruction">What Claude gets, which for a skill is a good deal longer.</param>
    private async Task RunCommandAsync(CommandLogItem entry, string commandText, string instruction)
    {
        if (document is null)
        {
            FailCommand("No dictation file.");
            return;
        }

        entry.CommandText = commandText;

        // Called off while channel 1 was being paused, or between the words and this.
        var cancellation = commandCancellation?.Token ?? CancellationToken.None;
        if (cancellation.IsCancellationRequested)
        {
            await AbandonCommandAsync(entry);
            return;
        }

        entry.Engine = config.Claude.Describe();  // replaced below by whatever actually answered
        entry.Status = CommandStatus.Running;
        ClearCommandWarning();

        CommandResult result;
        try
        {
            // Claude reads the file, not the window. One that cannot be written holds something older
            // than what the user is looking at, and editing that would bring it back.
            Flush();
        }
        catch (Exception ex)
        {
            FailCommand($"The dictation file could not be written: {ex.Message}");
            return;
        }

        claudeHasFile = true;
        try
        {
            result = await claudeRunner.RunAsync(instruction, document.MarkdownPath, cancellation);
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        {
            await AbandonCommandAsync(entry);
            return;
        }
        catch (Exception ex)
        {
            FailCommand($"Claude could not run: {ex.Message}");
            return;
        }

        entry.Duration = $"{result.Duration.TotalSeconds:0} s";
        entry.Engine = result.Model is { Length: > 0 }
            ? $"{result.Model} / {config.Claude.ResolveEffort()} effort"
            : config.Claude.Describe();

        if (!result.Success)
        {
            FailCommand(result.Summary);
            return;
        }

        try
        {
            // claude edited the file; the file is now the truth, so reload it into the buffer. The
            // editor was locked throughout, so what it holds is what the edit started from.
            var before = editor.Text;
            var reloaded = document.Read();
            claudeHasFile = false;
            entry.Response = result.Summary;

            // A run that asked a question, or decided there was nothing to do, still returns
            // success and a sentence. Reporting that as "done" makes a no-op look like work, and an
            // undo for it would stand in front of the one that was meant.
            if (string.Equals(before, reloaded, StringComparison.Ordinal))
            {
                entry.Status = CommandStatus.Unchanged;
            }
            else
            {
                editor.Text = reloaded;
                // A recording that was paused for this goes on where the text now ends. One whose text
                // did not change goes on where it was.
                insertOffset = reloaded.Length;
                entry.Status = CommandStatus.Succeeded;
                Stand(entry, before, reloaded);
                UpdateCounters();
            }
        }
        catch (Exception ex)
        {
            FailCommand($"The edited file could not be read back: {ex.Message}");
            return;
        }

        ReleaseCommand();
        RefreshUndo();

        // The card carries the summary and the undo; saying it a second time below would only make
        // the window look busy.
        await FinishCommandAsync();
        ExpireEditCard();
    }

    /// <summary>
    /// The edit did not happen. Said in the card, where the user has been watching it, and left there:
    /// unlike a change, this wants an answer. The words that were asked go back into the field, typed
    /// or spoken, so that trying again is one press of Enter.
    /// </summary>
    private void FailCommand(string message)
    {
        if (activeCommand is { } entry)
        {
            entry.Response = AsSentence(message) + (entry.Status == CommandStatus.Running ? " Your text is unchanged." : string.Empty);
            entry.Status = CommandStatus.Failed;
            Composer.PutBack(entry.CommandText);
        }

        // Before the release: what a Claude that failed half way through left is not another program's change.
        TryFlush();
        ReleaseCommand();

        // The history shows the same line.
        if (IsHistoryOpen)
            CloseEditCard();

        _ = FinishCommandAsync();
    }

    private static string AsSentence(string message)
    {
        var text = message.Trim();
        if (text.Length == 0)
            return "Claude failed and gave no reason.";

        return text[^1] is '.' or '!' or '?' ? text : text + ".";
    }

    /// <summary>Called off. Nothing to report, so nothing stays on the screen except the words, to be used again.</summary>
    private async Task AbandonCommandAsync(CommandLogItem entry)
    {
        entry.Status = CommandStatus.Cancelled;
        Composer.PutBack(entry.CommandText);

        // A claude that was stopped may have been half way through the file. The window shows what the
        // user has, so that is what the file has to say. Before the release, which would make it look like
        // the change of another program.
        TryFlush();
        ReleaseCommand();
        CloseEditCard();

        await FinishCommandAsync();
    }

    private void ReleaseCommand()
    {
        activeCommand = null;
        spokenCommand = null;
        commandReleasedEarly = false;
        capturingCommandClip = false;
        ClearCommandWarning();
        commandCancellation?.Dispose();
        commandCancellation = null;
        RefreshActivity();
    }

    /// <summary>
    /// The way out of a command, at any point of it: while it is being spoken, transcribed or carried
    /// out. Without one a misunderstood sentence locks the window for as long as the timeout allows.
    /// </summary>
    [RelayCommand]
    private async Task CancelEditAsync()
    {
        if (activeCommand is not { } entry || commandCancellation is not { IsCancellationRequested: false } cancellation)
            return;

        if (entry.Status == CommandStatus.Recording)
        {
            // Still held down: the release that follows finds no command that is its own.
            capturingCommandClip = false;
            capture.Stop();
            Level = 0;
            lock (clipGate)
            {
                commandClip?.Dispose();
                commandClip = null;
            }

            RefreshPause();
            if (!commandStarting)
            {
                await AbandonCommandAsync(entry);
                return;
            }
        }

        // Whoever is waiting picks it up: the pause, the transcriber or Claude. Only the pause lets the
        // user wait for it, so what can be taken off the screen at once is.
        cancellation.Cancel();
        if (commandStarting)
        {
            entry.Status = CommandStatus.Cancelled;
            CloseEditCard();
        }
    }

    /// <summary>Lives as long as the command; <see cref="CancelEditAsync"/> pulls it.</summary>
    private CancellationTokenSource? commandCancellation;

    private async Task FinishCommandAsync()
    {
        // A refused transition means someone else already finished this command. Resuming again
        // would start a second engine while the first one is still live.
        if (!machine.TryFinishCommand())
            return;

        RefreshState();

        if (machine.State == SessionState.Recording)
        {
            // A take that begins now has nobody to end it, and would be noted as missing.
            if (isClosing)
                return;

            // Stop was pressed while channel 1 was being paused for this command, so it never
            // reached the machine. Finish it here rather than resuming a recording the user ended.
            if (stopRequested)
            {
                CompleteStop();
                return;
            }

            try
            {
                PrepareEngine();
                if (SelectedDevice is not null)
                    capture.Start(SelectedDevice.Id);
                NoteWhatIsMissing(session);

                if (!IsWarning)
                    Inform("Recording resumed.");

                await ConnectEngineAsync();
            }
            catch (Exception ex)
            {
                // capture.Start is what throws here, and an abandoned engine keeps its event subscriptions.
                await SafeStopEngineAsync();
                capture.Stop();
                EndSession();
                FailRecording($"Could not resume recording: {ex.Message}");
                machine.TryStopRecording();
                RefreshState();
            }
        }

        // The latch belongs to a stop that is no longer happening: the session came back to Idle
        // some other way, and nothing between here and the next StartRecordingAsync would clear it.
        if (machine.State != SessionState.Recording)
            stopRequested = false;

        // Refused unless the session actually came to rest, so a resumed recording keeps it waiting.
        if (ApplyPendingConfigReload() && !IsWarning)
            Inform("The settings file changed and was reloaded.");
    }

    /// <summary>
    /// What the command field holds: an instruction as typed, or "/name" with whatever follows it.
    /// </summary>
    private async Task RunTypedAsync(string input, Action accepted)
    {
        var instruction = input;

        if (input.StartsWith('/'))
        {
            var end = input.TakeWhile(c => !char.IsWhiteSpace(c)).Count();
            var name = input[1..end];

            var command = skills.List().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            if (command is null)
            {
                WarnAboutCommand($"There is no /{name}. Type / to see what there is.");
                return;
            }

            try
            {
                instruction = command.Compose(input[end..]);
            }
            catch (Exception ex)
            {
                WarnAboutCommand($"/{name} could not be read: {ex.Message}");
                return;
            }
        }

        if (ClaimCommand(CommandStatus.Running) is not { } entry)
        {
            WarnAboutCommand("Claude is still busy with the last command. Yours stays in the field.");
            return;
        }

        // Taken from the field before the wait below, so that what is typed during it stays.
        entry.CommandText = input;
        accepted();

        await PauseForCommandAsync(keepMicrophone: false);
        await RunCommandAsync(entry, input, instruction);
    }

    // ---------------------------------------------------------------- the card and the history

    public bool HasHistory => CommandLog.Count > 0;

    /// <summary>Whether there is anything behind the button: an edit, or an original that differs from the page.</summary>
    public bool ShowsHistory => HasHistory || CanRestoreRaw || IsHistoryOpen;

    partial void OnIsHistoryOpenChanged(bool value) => OnPropertyChanged(nameof(ShowsHistory));

    /// <summary>The page went from one text to the other, and an undo can take it back.</summary>
    private void Stand(CommandLogItem entry, string before, string after)
    {
        entry.TextBefore = before;
        entry.TextAfter = after;
        standing.Push(entry);
    }

    /// <summary>Undo takes the newest edit still standing; its row is the one that offers it, and its card.</summary>
    private void RefreshUndo()
    {
        var next = CanRevert ? standing.Peek() : null;
        foreach (var item in CommandLog)
            item.IsNextUndo = ReferenceEquals(item, next);

        OnPropertyChanged(nameof(CanRevert));
    }

    [RelayCommand]
    private void ToggleHistory()
    {
        IsHistoryOpen = !IsHistoryOpen;
        if (IsHistoryOpen && CurrentEdit is not { IsBusy: true })
            CloseEditCard();
    }

    /// <summary>Whether anybody can see the card at all, and whether the pointer is on it.</summary>
    private bool windowIsActive = true;

    /// <summary>How often the user has gone to another window. Tells whether they stayed here all along.</summary>
    private int departures;
    private bool pointerIsOnCard;

    /// <summary>Said and done. A failure is not: it stays until it is dismissed or the next thing starts.</summary>
    private bool CardIsDone => IsEditCardOpen && CurrentEdit is { IsBusy: false, IsFailed: false };

    /// <summary>
    /// The edit is done and has been said. The card stays for a moment, with its undo, and leaves by
    /// itself. Claude takes long enough to go back to the terminal, and an undo that ran out over
    /// there was never offered: the clock runs only while the window is in front, and not while the
    /// pointer is on the card.
    /// </summary>
    private void ExpireEditCard()
    {
        if (!CardIsDone)
            return;

        // The history shows the same line with the same undo.
        if (IsHistoryOpen)
        {
            CloseEditCard();
            return;
        }

        // Zen mode does not show it at all.
        IsEditCardExpiring = windowIsActive && !pointerIsOnCard && !IsZen;
        if (IsEditCardExpiring)
            editCardExpiry.Restart();
        else
            editCardExpiry.Stop();
    }

    /// <summary>The window came to the front, or left it.</summary>
    public void WindowActivated(bool active)
    {
        windowIsActive = active;
        if (!active)
            departures++;

        // Once running it runs on: leaving after having seen it is an answer too.
        if (active && !IsEditCardExpiring)
            ExpireEditCard();
    }

    /// <summary>
    /// Back from the editor the file was opened in. Not part of <see cref="WindowActivated"/>: the click that
    /// brings the window to the front can be one on Undo, and a row put in above it would be hit instead.
    /// </summary>
    public void CatchUpWithFile() => TryTakeOutsideChange();

    /// <summary>The pointer is on the card: somebody is reading it, or on the way to Undo.</summary>
    public void HoldEditCard(bool held)
    {
        pointerIsOnCard = held;
        ExpireEditCard();
    }

    [RelayCommand]
    private void CloseEditCard()
    {
        editCardExpiry.Stop();
        IsEditCardExpiring = false;
        IsEditCardOpen = false;

        // The next card meets the pointer anew; a leave that was never reported would hold it forever.
        pointerIsOnCard = false;
    }

    /// <summary>Once a second while a take or an edit is running.</summary>
    private void Tick()
    {
        OnPropertyChanged(nameof(RecordingTime));

        if (activeCommand is { Status: CommandStatus.Running } running)
            running.Duration = $"{(DateTimeOffset.Now - running.StartedAt).TotalSeconds:0} s";
    }

    /// <summary>
    /// Puts the words as spoken back into the buffer, whatever the commands did since. The current
    /// text is snapshotted first, so this is one more revertible step, not a way to lose work.
    /// </summary>
    [RelayCommand]
    private void RestoreRaw()
    {
        if (document is null || IsBusy || !CanRestoreRaw)
            return;

        TryTakeOutsideChange();

        var raw = document.RawText;
        var entry = new CommandLogItem
        {
            CommandText = "Back to the original dictation",
            Status = CommandStatus.Succeeded,
            Response = "The text is what you said again, before any edit.",
        };
        Stand(entry, editor.Text, raw);
        CommandLog.Insert(0, entry);

        editor.Text = raw;
        insertOffset = raw.Length;
        TryFlush();

        IsHistoryOpen = false;
        RefreshUndo();
        OnPropertyChanged(nameof(CanRestoreRaw));
        if (!IsWarning)
            Inform("Original dictation restored.");
    }

    [RelayCommand]
    private void RevertLastCommand()
    {
        if (document is null || activeCommand is not null)
            return;

        if (!standing.TryPop(out var entry))
        {
            Inform("Nothing to undo.", isAMiss: true);
            return;
        }

        var before = entry.TextBefore;
        string? restored;
        if (entry.TextAfter.Length > 0 || editor.Text.Length == 0)
            restored = EditUndo.Apply(before, entry.TextAfter, editor.Text);
        // The page was cleared, and Ctrl+Z has brought the text back already.
        else if (editor.Text.StartsWith(before.TrimEnd(), StringComparison.Ordinal))
            restored = editor.Text;
        // Cleared and written on again: two texts, not one with a gap closed.
        else
            restored = $"{before.TrimEnd()}\n\n{editor.Text}";

        var note = string.Empty;

        // Spoken or typed into the middle of what the edit wrote. What was typed there was about the
        // edit and goes with it. What was said was not, and has no other place left than the end.
        if (restored is null)
        {
            var typed = editor.Text;
            restored = before;
            foreach (var said in entry.SaidSince)
            {
                restored += (restored.Length > 0 && !char.IsWhiteSpace(restored[^1]) ? " " : string.Empty) + said;
                if (typed.IndexOf(said, StringComparison.Ordinal) is >= 0 and var at)
                    typed = typed.Remove(at, said.Length);
            }

            if (entry.SaidSince.Count > 0)
                note = " What you said since is at the end.";
            if (!SameWords(typed, entry.TextAfter) && editor.Text != before)
                note += " What you typed since went with it; Ctrl+Z brings it back.";
        }

        editor.Text = restored;
        insertOffset = restored.Length;
        entry.Undone?.Invoke();
        entry.Status = CommandStatus.Reverted;
        // In the history too: at the bottom it is gone after a moment, and not there at all beside a warning.
        if (note.Length > 0)
            entry.Response = AsSentence(entry.Response) + note;
        TryFlush();

        CloseEditCard();
        IsHistoryOpen = false;
        RefreshUndo();
        OnPropertyChanged(nameof(CanRestoreRaw));
        if (IsWarning)
            return;

        // By the hotkey, with no page to see it on.
        if (IsZen && entry.TextAfter.Length == 0 && !string.IsNullOrWhiteSpace(restored))
            Inform($"Your text is back on the page. {GoesAlong}{note}", isAMiss: true);
        else
            Inform($"Undone: {entry.CommandText}{(note.Length > 0 ? "." : string.Empty)}{note}", isAMiss: IsZen);
    }

    // ---------------------------------------------------------------- output

    [RelayCommand]
    private Task CopyAsync() => CopyPageAsync();

    /// <summary>
    /// Zen mode's way out for whoever has no herdr. It ends the take, as To herdr does, and clears the page:
    /// over there nobody sees what is still on it, and it would go along with the next one.
    /// </summary>
    [RelayCommand]
    private async Task CopyAwayAsync()
    {
        if (!CanCopyAway)
            return;

        if (IsRecording)
        {
            IsAwaitingLastWords = true;
            try
            {
                await StopRecordingAsync();
            }
            finally
            {
                IsAwaitingLastWords = false;
            }

            // Something is missing, which is being said. What there is stays, for a second press.
            if (isClosing || recordingFailure is not null)
            {
                NoteLoss("Not copied.");
                return;
            }

            if (machine.State != SessionState.Idle || IsCommandActive)
            {
                // Not a warning about the command: that would be over with the edit it is about.
                Warn("Not copied, because an edit started first. Press Copy again when it is done.");
                warningIsAboutCopy = true;
                return;
            }
        }

        var copied = editor.Text;
        if (await CopyPageAsync() && CanClear && editor.Text == copied)
            ClearPage("Cleared the page, because its text is on the clipboard now.");
    }

    /// <summary>True when the text is on the clipboard.</summary>
    private async Task<bool> CopyPageAsync()
    {
        // Copy was the one control left live during Commanding, and it flushes: the buffer would
        // have been written straight over the edit claude was making to the same file.
        if (machine.State == SessionState.Commanding)
        {
            WarnAboutCommand("Claude is editing the text. Wait for it to finish, or cancel it.");
            return false;
        }

        TryFlush();

        // Nothing but the note on the clipboard would replace whatever was on it with noise.
        if (string.IsNullOrWhiteSpace(editor.Text))
        {
            if (!IsWarning)
                Inform("Nothing to copy yet.", isAMiss: true);
            return false;
        }

        if (!await editor.CopyToClipboardAsync(OutgoingText))
        {
            Warn("Another program is holding the clipboard. Try Copy again.");
            return false;
        }

        JustCopied = true;
        copiedExpiry.Restart();
        lossNote = string.Empty;
        RefreshLoss();
        if (warningIsAboutCopy)
            IsWarning = false;
        if (!IsWarning)
            Inform(CopiesNote ? "Copied, with the dictation note" : "Copied");
        return true;
    }

    partial void OnJustCopiedChanged(bool value)
    {
        OnPropertyChanged(nameof(CopyButtonText));
        OnPropertyChanged(nameof(ZenCopyButtonText));
    }

    /// <summary>The text on its way to a reader who did not hear it.</summary>
    private string OutgoingText => Outgoing(editor.Text);

    private string Outgoing(string text) => CopiesNote ? $"{config.Copy.ResolveNote()}\n\n{text}" : text;

    /// <summary>Copy, switch window, paste - in one press, for whoever works in herdr.</summary>
    [RelayCommand]
    private async Task SendToHerdrAsync()
    {
        if (!CanSendToHerdr)
            return;

        IsAwaitingLastWords = IsRecording;
        IsSending = true;
        HerdrResult result;
        string sent;
        // As it was on the button when it was pressed.
        var pressEnter = PressesEnter;
        var (departuresBefore, commandBefore) = (departures, Composer.Text);
        // Asked while the last words are still on their way: on Windows herdr builds an SSH connection for every
        // question to another machine, and one after the other is what the wait was made of.
        var looking = IsRecording ? herdr.FindTargetAsync() : null;
        try
        {
            if (IsRecording)
            {
                await StopRecordingAsync();
                IsAwaitingLastWords = false;

                if (isClosing)
                    return;

                // Something is missing, which is being said. That the rest has not gone out belongs to it.
                if (recordingFailure is not null)
                {
                    if (NoteLoss("Not sent to herdr."))
                        return;

                    var failure = StatusMessage;
                    Warn($"{failure.TrimEnd('.')}. Not sent to herdr.");
                    failureUnderNotSent = (StatusMessage, failure);
                    return;
                }

                if (machine.State != SessionState.Idle || IsCommandActive)
                {
                    WarnAboutHerdr("Not sent, because an edit started first. Press To herdr again when it is done.");
                    return;
                }
            }

            TryFlush();
            if (string.IsNullOrWhiteSpace(editor.Text))
            {
                if (!IsWarning)
                    Inform("Nothing to send yet.", isAMiss: true);
                return;
            }

            sent = editor.Text;
            var outgoing = OutgoingText;
            var target = looking is not null && departures == departuresBefore ? await looking : null;
            // Somebody who has been away may be looking at another pane by now.
            result = await herdr.PasteAsync(outgoing, departures == departuresBefore ? target : null, pressEnter);
        }
        finally
        {
            IsSending = false;
            IsAwaitingLastWords = false;
        }

        if (!result.Success)
        {
            WarnAboutHerdr(result.Message);
            return;
        }

        // The next dictation is the next message, and with this one still on the page it would go along again.
        // Not when something has been added since: that is over here only.
        TryTakeOutsideChange();
        var untouched = CanClear && editor.Text == sent;
        if (untouched)
            ClearPage("Cleared the page, because its text is in herdr now.");

        JustSent = true;
        sentExpiry.Restart();
        lossNote = string.Empty;
        RefreshLoss();
        if (warningIsAboutHerdr)
            IsWarning = false;
        // It has been sent now. That the take broke off is as true as before.
        else if (IsWarning && StatusMessage == failureUnderNotSent.Shown)
            Warn(failureUnderNotSent.Failure);
        if (result.AwaitsEnter)
            WarnAboutHerdr(result.Message);
        else if (!IsWarning)
            Inform(result.Message);

        // What is left to do is over there: Enter, or to watch what comes of it. Only for somebody who has been waiting for it. Whoever
        // has gone somewhere else is not called back, and whoever has begun something here - a take, a command,
        // half a sentence in the field - would finish it in the input over there.
        // A take that is still connecting has not changed anything else yet.
        if (!untouched || IsBusy || departures != departuresBefore || Composer.Text != commandBefore || isClosing)
            return;

        if (await ShowHerdrAsync())
        {
            // Taken away from the card before it could be read. Its time starts when the user is back.
            editCardExpiry.Stop();
            IsEditCardExpiring = false;
        }
        else if (!IsWarning)
        {
            Inform($"{result.Message}. Its window did not come to the front.", isAMiss: true);
        }
    }

    /// <summary>The warning about a take that broke off on its way to herdr, and what it said without herdr.</summary>
    private (string? Shown, string Failure) failureUnderNotSent;

    private async Task<bool> ShowHerdrAsync()
    {
        // It talks to other programs' windows, and one of them can hang. Whoever has been told that the window
        // did not come has gone on, and is not to be taken there after all.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var token = limit.Token;
        try
        {
            return await Task.Run(() => ShowHerdr(token), token).WaitAsync(token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>A seam: the tests have no other window to go to.</summary>
    internal Func<CancellationToken, bool> ShowHerdr { get; set; } = HerdrWindow.Activate;

    /// <summary>Remembered for the next start, and only for that: another open window keeps its place.</summary>
    [RelayCommand]
    private void TogglePin()
    {
        IsPinned = !IsPinned;
        SaveSetting(c => c.AlwaysOnTop = IsPinned);
    }

    partial void OnIsPinnedChanged(bool value) => OnPropertyChanged(nameof(PinTooltip));

    [RelayCommand]
    private void ToggleZen() => IsZen = !IsZen;

    partial void OnIsZenChanged(bool value)
    {
        RefreshZenNotice();

        MentionText();

        // What was cleared in there can be undone out here, and the time for it begins when it can be seen.
        if (!value)
            ExpireEditCard();
    }

    /// <summary>Only the page shows it, and what is sent from the row is all of it.</summary>
    private void MentionText()
    {
        if (IsZen && CharacterCount > 0 && !IsRecording && !IsWarning)
            Inform($"There is text on the page. {GoesAlong}", isAMiss: true);
    }

    private const string GoesAlong = "It goes along with what you say next.";

    /// <summary>The cross on the card beside the row.</summary>
    [RelayCommand]
    private void DismissZenNotice()
    {
        if (FailedEdit is not null && !IsWarning)
            CloseEditCard();

        var wasWarning = IsWarning;
        IsWarning = false;
        MessageIsFresh = false;

        // There was no room for it while the warning stood there.
        if (wasWarning)
            MentionText();
    }

    /// <summary>
    /// An empty page for the next thought. A step like any edit: it stands in the history and can be
    /// undone, and what was said is in the raw file either way.
    /// </summary>
    [RelayCommand]
    private void Clear()
    {
        if (document is null || !CanClear)
            return;

        TryTakeOutsideChange();
        ClearPage("Cleared the page.");
    }

    private void ClearPage(string response)
    {
        var entry = new CommandLogItem
        {
            CommandText = "Clear",
            Status = CommandStatus.Succeeded,
            Response = response,
            Undone = document!.RejoinPage,
        };
        Stand(entry, editor.Text, string.Empty);
        CommandLog.Insert(0, entry);

        editor.Text = string.Empty;
        insertOffset = 0;
        document.BeginPage();
        TryFlush();

        CurrentEdit = entry;
        IsHistoryOpen = false;
        IsEditCardOpen = true;
        RefreshUndo();
        ExpireEditCard();
        UpdateCounters();
    }

    /// <summary>Let go too early, which is what it is there for. Says how it works.</summary>
    [RelayCommand]
    private void ExplainClear()
    {
        if (!IsWarning)
            Inform("Hold the button to clear the page.");
    }

    /// <summary>A seam: the tests must not start an editor.</summary>
    internal Func<string, IDisposable?> OpenFile { get; set; } =
        path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    /// <summary>Opens the file in whatever this computer opens markdown with.</summary>
    [RelayCommand]
    private void OpenDictation()
    {
        if (document is null)
            return;

        // The file is Claude's while it works, and half of what is in it then.
        if (machine.State != SessionState.Commanding)
            TryFlush();

        try
        {
            using var _ = OpenFile(document.MarkdownPath);
        }
        catch (Exception ex)
        {
            Warn($"The file could not be opened: {ex.Message}");
        }
    }

    /// <summary>
    /// The file was changed in another program. What was changed there and what was written here since
    /// are put together; where they collide the window keeps its own, and undo has the other. Without
    /// this the next save would write over it without a word. Throws when the file cannot be read, which has
    /// to keep the caller from writing it.
    /// </summary>
    private void TakeOutsideChange()
    {
        if (claudeHasFile || document?.ReadOutsideChange() is not { } theirs)
            return;

        var mine = editor.Text;
        var both = theirs == mine ? mine
            // Two texts begun on an empty page have no place in common to be put together at.
            : document.Known.Length == 0 && mine.Length > 0 ? $"{theirs.TrimEnd()}\n\n{mine}"
            : EditUndo.Apply(theirs, document.Known, mine);
        document.Accept(theirs);

        // Typed over there and here alike.
        if (theirs == mine)
            return;

        var text = both ?? mine;
        var entry = new CommandLogItem
        {
            CommandText = "Changed in another program",
            Status = CommandStatus.Succeeded,
            Response = both is null
                ? "Kept the text here, because the two could not be put together. Undo takes the one from the file."
                : "Took the change over from the file.",
            Undone = () =>
            {
                if (StatusMessage == Conflict)
                    IsWarning = false;
            },
        };
        Stand(entry, both is null ? theirs : mine, text);

        // Under a command that has only been given yet: what it does comes after this.
        CommandLog.Insert(activeCommand is null ? 0 : CommandLog.IndexOf(activeCommand) + 1, entry);

        if (text != mine)
        {
            insertOffset = EditUndo.Follow(insertOffset, mine, text);
            editor.Text = text;
        }

        RefreshUndo();
        if (IsWarning)
            return;

        // The first asks for a decision and must outlast the "Copied" that may follow at once.
        if (both is null)
            Warn(Conflict);
        else
            Inform("The file was changed in another program. See Edits.");
    }

    private const string Conflict =
        "The file was changed in another program too, and the two could not be put together. The text here stayed; undo in Edits takes the other one.";

    /// <summary>For the moments that do not write: a file that is being saved over there is read the next time.</summary>
    private void TryTakeOutsideChange()
    {
        try
        {
            TakeOutsideChange();
        }
        catch (Exception)
        {
            // Nothing is lost by waiting, and nothing is written before it has been read.
        }
    }

    /// <summary>
    /// Writes the in-memory buffer to the file. Called on every state change and on copy. What Claude
    /// left in it when it failed or was called off is no change to keep.
    /// </summary>
    private void Flush()
    {
        TakeOutsideChange();

        // A stop that the closing window has overtaken. Its empty page must not bring the file back.
        if (isClosing && editor.Text.Length == 0 && !File.Exists(DocumentPath))
            return;

        document?.Flush(editor.Text);

        if (activeCommand is not { Status: CommandStatus.Running })
            claudeHasFile = false;
    }

    /// <summary>Not when there is text that could not be written: then the empty file is the only trace of it.</summary>
    private bool DiscardEmptyPage() => editor.Text.Length == 0 && document?.DiscardIfEmpty() == true;

    /// <summary>
    /// For everything that goes on without the file: a sync client or a virus scanner holds it for a
    /// moment, and the text is still in the window. The next write catches up.
    /// </summary>
    private void TryFlush()
    {
        try
        {
            Flush();
        }
        catch (Exception ex)
        {
            Warn($"The dictation file could not be written: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------- devices, config, state

    /// <summary>
    /// The picker is opening. Brings the list up to date around the selection, so a headset that
    /// was plugged in a moment ago is simply there. Says nothing: the list is the answer.
    /// </summary>
    public void RescanDevices()
    {
        var present = deviceEnumerator.GetCaptureDevices();

        foreach (var gone in Devices.Except(present).ToList())
            Devices.Remove(gone);

        foreach (var added in present.Except(Devices).ToList())
            Devices.Add(added);
    }

    private void RefreshDevices()
    {
        Devices.Clear();
        foreach (var device in deviceEnumerator.GetCaptureDevices())
            Devices.Add(device);

        var configured = deviceEnumerator.Find(config.MicrophoneDeviceId);
        if (configured is not null)
        {
            SelectedDevice = Devices.FirstOrDefault(d => d.Id == configured.Id);
            return;
        }

        SelectedDevice = null;
        if (Devices.Count == 0)
            Warn("No capture devices found.");
        else if (!string.IsNullOrEmpty(config.MicrophoneDeviceId))
            Warn($"Configured microphone '{config.MicrophoneDeviceName}' is gone - pick another one.");
        else
            Warn("Pick a microphone to start.");
    }

    [RelayCommand]
    private void OpenConfig()
    {
        try
        {
            // There has to be a file to open. Every setting is written the moment it is changed, so one
            // that is there is left alone - above all one that could not be read and is being opened
            // to be repaired.
            if (!File.Exists(configStore.ConfigPath))
                configStore.Save(config);

            using var _ = Process.Start(new ProcessStartInfo(configStore.ConfigPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Warn($"The settings file could not be opened: {ex.Message}");
        }
    }

    /// <summary>
    /// Reads the file and applies everything in it that can change without a restart. False when
    /// the file could not be parsed, and then nothing is applied: the alternative is adopting
    /// defaults and writing them back over the file on the next microphone pick, which turns a
    /// typo into the loss of every setting - and of the text the user was about to fix.
    /// </summary>
    private bool LoadConfigFromDisk()
    {
        var loaded = configStore.LoadDetailed();
        configReloadPending = false;

        if (loaded.Broken)
        {
            configBroken = true;
            return false;
        }

        // The warning about the broken file has been answered. Taken down before anything below gets
        // to raise one of its own.
        if (configBroken)
            IsWarning = false;

        configBroken = false;

        var preReleasesBefore = GetsPreReleases;
        config = loaded.Config;
        postProcessor = new TextPostProcessor(config.Dictionary);

        var hotkeysBefore = HotkeysEnabled;

        // Saving stays suppressed until the last of these has run. RefreshDevices assigns
        // SelectedDevice, which saves - so a reload used to echo the other window's file straight
        // back to disk, waking that window in turn.
        suppressConfigSave = true;
        SelectedSttMode = config.SttMode;
        HotkeysEnabled = config.Hotkeys.Enabled;
        RefreshLanguages();

        ApplyHotkeys();
        RefreshDevices();

        OnPropertyChanged(nameof(CopiesNote));
        OnPropertyChanged(nameof(CopyNoteTooltip));
        OnPropertyChanged(nameof(CopyButtonTooltip));
        OnPropertyChanged(nameof(PressesEnter));
        OnPropertyChanged(nameof(HerdrButtonTooltip));
        OnPropertyChanged(nameof(ZenCopyButtonTooltip));
        suppressConfigSave = false;

        ConfigChanged?.Invoke();

        if (preReleasesBefore != GetsPreReleases)
        {
            RefreshUpdateKind();
            _ = CheckForUpdatesAsync();
        }

        // The switch is a privacy control, and this path installs or removes a system-wide keyboard
        // hook without anyone touching this window - the setter's own message is suppressed here,
        // because as far as it knows this is a load. Say it out loud, over anything else this
        // reload has to report: "off" reaching every window is the point, and "on" arriving by
        // itself is the half that had better not be silent.
        if (hotkeysBefore != HotkeysEnabled)
            Warn(HotkeysEnabled
                ? "The settings file turned the global hotkeys on. They work while another window has focus."
                : "The settings file turned the global hotkeys off. Nothing outside this window can start a recording.");

        return true;
    }

    /// <summary>The settings are not what they were, and it was not the settings window that changed them.</summary>
    internal event Action? ConfigChanged;

    public SettingsViewModel OpenSettings() => new(this, () => config, ChangeSetting);

    /// <summary>
    /// A change out of the settings window. Unlike a reload it does not wait for a take to end, because it brings
    /// no other microphone. Only the hotkeys wait for a command to end: reinstalling the hook under a key that is
    /// held down loses its release.
    /// </summary>
    private void ChangeSetting(Action<MumblrConfig> change)
    {
        var keysBefore = Keys();
        SaveSetting(change);

        postProcessor = new TextPostProcessor(config.Dictionary);
        suppressConfigSave = true;
        RefreshLanguages();
        suppressConfigSave = false;

        OnPropertyChanged(nameof(CopyNoteTooltip));
        OnPropertyChanged(nameof(PressesEnter));
        OnPropertyChanged(nameof(HerdrButtonTooltip));

        if (keysBefore == Keys())
            return;

        OnPropertyChanged(nameof(HotkeySwitchTooltip));
        if (CanToggleHotkeys)
            ApplyHotkeys();
        else
            configReloadPending = true;

        (string, string, string, string) Keys() =>
            (config.Hotkeys.ToggleRecording, config.Hotkeys.CommandHoldKey, config.Hotkeys.Copy, config.Hotkeys.RevertCommand);
    }

    partial void OnSelectedDeviceChanged(AudioDeviceInfo? value)
    {
        OnPropertyChanged(nameof(MicrophoneTooltip));
        OnPropertyChanged(nameof(TraceTooltip));
        OnPropertyChanged(nameof(ZenGripTooltip));

        if (suppressConfigSave || value is null)
            return;

        SaveSetting(c =>
        {
            c.MicrophoneDeviceId = value.Id;
            c.MicrophoneDeviceName = value.Name;
        });
    }

    /// <summary>Rebuilds the picker from the config and selects what the config names. Callers suppress saving.</summary>
    private void RefreshLanguages()
    {
        Languages.Clear();
        Languages.Add(AutoLanguage);

        foreach (var code in (config.Stt.Languages ?? []).Select(code => code?.Trim() ?? string.Empty).Where(code => code.Length > 0))
            if (!Languages.Contains(code))
                Languages.Add(code);

        // An unknown code in the config is still the user's choice: offer it as-is rather than
        // silently replacing it with auto.
        var current = config.Stt.LanguageCode?.Trim();
        if (!string.IsNullOrEmpty(current) && !Languages.Contains(current))
            Languages.Add(current);

        SelectedLanguage = string.IsNullOrEmpty(current) ? AutoLanguage : current;
    }

    partial void OnSelectedLanguageChanged(string? value)
    {
        // Rebuilding the list pushes a null through the binding; that is not a choice.
        if (suppressConfigSave || value is null)
            return;

        SaveSetting(c => c.Stt.LanguageCode = IsAutoLanguage(value) ? null : value.Trim());
    }

    /// <summary>
    /// Applies one setting to this session and to the file. One that cannot be persisted still applies
    /// here; the user is told rather than crashed.
    ///
    /// The change and not the config, because the file may have moved on: edited by hand or by another
    /// window while this one is busy and the reload has to wait. Writing this window's copy over it
    /// would undo that edit without anybody having seen it.
    /// </summary>
    private void SaveSetting(Action<MumblrConfig> change)
    {
        change(config);

        try
        {
            // Pending counts as moved on: this window has read the change, perhaps even written on top of
            // it, but still runs on what it had before.
            if (File.Exists(configStore.ConfigPath) && (configBroken || configReloadPending || configStore.ChangedOnDisk()))
            {
                var theirs = configStore.LoadDetailed();
                if (theirs.Broken)
                {
                    configBroken = true;
                    Warn("Applied for now, but not saved: the settings file could not be read. " + FixTheFile);
                    return;
                }

                change(theirs.Config);
                configStore.Save(theirs.Config);

                // Written here, so the watcher takes it for this window's own. Not from inside a
                // picker's change either: the reload rebuilds the list it is choosing from.
                configReloadPending = true;
                Dispatcher.UIThread.Post(() => ApplyPendingConfigReload());
                return;
            }

            configStore.Save(config);

            // It was broken and has been deleted. There is a good one again.
            if (configBroken)
                IsWarning = false;
            configBroken = false;
        }
        catch (Exception ex)
        {
            Warn($"Applied for now, but the settings file could not be saved: {ex.Message}");
        }
    }

    partial void OnSelectedSttModeChanged(SttMode value)
    {
        OnPropertyChanged(nameof(PageHint));

        if (suppressConfigSave)
            return;

        SaveSetting(c => c.SttMode = value);
    }

    partial void OnIsRecordingChanged(bool value)
    {
        OnPropertyChanged(nameof(RecordButtonText));
        OnPropertyChanged(nameof(RecordButtonTooltip));
        OnPropertyChanged(nameof(HerdrButtonTooltip));
        OnPropertyChanged(nameof(ZenCopyButtonTooltip));
        OnPropertyChanged(nameof(PageHint));
        OnPropertyChanged(nameof(IsYourVoice));
    }

    partial void OnIsCommandingChanged(bool value)
    {
        OnPropertyChanged(nameof(PageHint));
        RefreshActivity();
    }

    partial void OnCurrentEditChanged(CommandLogItem? oldValue, CommandLogItem? newValue)
    {
        if (oldValue is not null)
            oldValue.PropertyChanged -= OnCurrentEditPropertyChanged;
        if (newValue is not null)
            newValue.PropertyChanged += OnCurrentEditPropertyChanged;

        RefreshActivity();
        RefreshZenNotice();
    }

    partial void OnDocumentPathChanged(string value)
    {
        RefreshFooter();
    }

    partial void OnMessageIsFreshChanged(bool value) => RefreshFooter();

    partial void OnStatusMessageChanged(string value) => RefreshFooter();

    partial void OnIsWarningChanged(bool value) => RefreshFooter();

    private void RefreshFooter()
    {
        RefreshZenNotice();
        OnPropertyChanged(nameof(FooterText));
        OnPropertyChanged(nameof(FooterTooltip));
    }

    private void ApplyHotkeys()
    {
        OnPropertyChanged(nameof(HotkeySwitchTooltip));

        // It was about the keys from before. If they still do not work it comes again.
        if (IsWarning && StatusMessage == hotkeyWarning)
            IsWarning = false;
        hotkeyWarning = null;

        if (!config.Hotkeys.Enabled)
        {
            hotkeysActive = false;
            RefreshButtonTooltips();
            if (!hotkeys.Stop())
                Warn("The keyboard hook could not be removed - restart mumblr to be sure the hotkeys are off.");
            return;
        }

        // Whether they registered is what the tooltips go by. Why they did not arrives through
        // RegistrationFailed, as a warning.
        hotkeysActive = hotkeys.Start(config.Hotkeys);
        RefreshButtonTooltips();
    }

    /// <summary>What the last registration complained about.</summary>
    private string? hotkeyWarning;

    private void OnHotkey(HotkeyAction action) => Dispatcher.UIThread.Post(() =>
    {
        // The service is stopped while the switch is off; this guard is for a chord that
        // arrives anyway, and it does not trust the unhook.
        if (!HotkeysEnabled)
            return;

        switch (action)
        {
            case HotkeyAction.ToggleRecording:
                _ = ToggleRecordingAsync();
                break;
            case HotkeyAction.Copy:
                // As the button does it there: nobody would see that the page still has it.
                if (!IsZen)
                    _ = CopyAsync();
                else if (CopyAwayCommand.CanExecute(null))
                    _ = CopyAwayCommand.ExecuteAsync(null);
                break;
            case HotkeyAction.RevertCommand:
                RevertLastCommand();
                break;
        }
    });

    /// <summary>Edge memory for the attention calls. Its own field: IsRecording has a public setter.</summary>
    private bool wasRecording;

    /// <summary>One window per repository is the way this is meant to run, so the title says which.</summary>
    private string Folder
    {
        get
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(TargetDirectory));
            return name.Length == 0 || name.Equals("mumblr", StringComparison.OrdinalIgnoreCase) ? "mumblr" : $"{name} - mumblr";
        }
    }

    private void RefreshState()
    {
        var recording = machine.State == SessionState.Recording;
        if (recording && !wasRecording)
            attention.Begin();
        else if (!recording && wasRecording)
            attention.End();

        wasRecording = recording;
        IsRecording = recording;
        WindowTitle = recording ? $"\u25CF Recording - {Folder}" : Folder;
        IsCommanding = machine.State == SessionState.Commanding;

        clock.IsEnabled = machine.State != SessionState.Idle;
        if (recording)
            take.Start();
        else
            take.Stop();

        OnPropertyChanged(nameof(RecordingTime));
        OnPropertyChanged(nameof(RecordButtonText));
        RefreshActivity();

        editor.IsReadOnly = machine.IsEditorLocked;
        RefreshUndo();
        OnPropertyChanged(nameof(CanRestoreRaw));
        OnPropertyChanged(nameof(CanToggleHotkeys));
        ToggleHotkeysCommand.NotifyCanExecuteChanged();
        ToggleRecordingCommand.NotifyCanExecuteChanged();
        PutBackSoon();
    }

    /// <summary>Something happened. Said once, in the footer, for a few seconds.</summary>
    /// <param name="isAMiss">What was asked for did not happen, which Zen mode has to say as well.</param>
    private void Inform(string message, bool isAMiss = false)
    {
        if (BrokenFileIsOnShow)
            return;

        messageIsAMiss = isAMiss;
        StatusMessage = message;
        IsWarning = false;
        MessageIsFresh = true;
        messageExpiry.Restart();
    }

    private bool messageIsAMiss;

    /// <summary>
    /// The one warning that no message takes away, only another warning: until the file is fixed no setting
    /// is kept, and nothing else in the window shows it. The user can still dismiss it.
    /// </summary>
    private bool BrokenFileIsOnShow => configBroken && IsWarning;

    /// <summary>Nothing to say, and what was said before is over.</summary>
    private void ClearMessage()
    {
        if (BrokenFileIsOnShow)
            return;

        StatusMessage = string.Empty;
        IsWarning = false;
    }

    /// <summary>Something needs the user. Stands over the text until the next message or a click on its cross.</summary>
    private void Warn(string message)
    {
        StatusMessage = message;
        IsWarning = true;
        warningIsAboutCommand = false;
        warningIsAboutHerdr = false;
        warningIsAboutCopy = false;
    }

    /// <summary>
    /// The only kind the next command answers by running. A file that could not be written or a
    /// microphone that is gone is still so afterwards, and has to be left standing.
    /// </summary>
    private void WarnAboutCommand(string message)
    {
        Warn(message);
        warningIsAboutCommand = true;
    }

    private void WarnAboutHerdr(string message)
    {
        Warn(message);
        warningIsAboutHerdr = true;
    }

    private void ClearCommandWarning()
    {
        if (warningIsAboutCommand)
            IsWarning = false;
    }

    private bool warningIsAboutCommand;

    /// <summary>A seam: nobody wants to sit that out in a test.</summary>
    internal TimeSpan? WaitsAtClosing { get; set; }

    /// <summary>Answered by the next one that arrives, for the same reason.</summary>
    private bool warningIsAboutHerdr;

    private bool warningIsAboutCopy;

    [RelayCommand]
    private void DismissWarning() => IsWarning = false;

    /// <summary>
    /// The window is closing and this is the last chance to write anything. It blocks the UI thread, so
    /// nothing in here may wait for something that needs that thread to finish.
    /// </summary>
    public void Shutdown()
    {
        isClosing = true;
        attention.End();

        // Kills Claude inside the call. Left running it would go on editing a file nobody is looking at,
        // with no undo for what it does.
        Try(() => commandCancellation?.Cancel());
        Try(rescueCancellation.Cancel);
        Try(capture.Stop);

        var current = engine;
        engine = null;
        if (current is not null)
        {
            // Committed words are only queued by this handler, and a failure is only noted.
            current.PartialTranscript -= OnPartialTranscript;
            engineStop = Task.Run(() => current.StopAsync());
        }

        // What is there already, in case Windows is signing out and does not wait for the rest. That the take has no
        // text yet has been noted since it began.
        var unfinished = session is { To: null } ? session : null;
        Try(Flush);

        // Realtime owes at most the last words. Batch owes the whole take: it is uploaded only now, and
        // the window is gone by this point, so nobody is kept waiting for it.
        Try(() => engineStop.Wait(WaitsAtClosing ?? TimeSpan.FromSeconds(SelectedSttMode == SttMode.Batch ? 60 : 6)));
        Try(DrainSegments);
        Try(() => EndUnfinished(unfinished));

        // Fetched, and still waiting for the take that has just ended. Claude's half of an edit is no place for it.
        if (activeCommand is null)
            Try(PutBackNow);
        Try(Flush);

        // Again: a note that could not be deleted when the take ended would say for good that its text is missing.
        Try(() => NoteWhatIsMissing());
        DiscardEmptyPage();
        Dispose();

        static void Try(Action step)
        {
            try
            {
                step();
            }
            catch (Exception)
            {
                // Nothing left to report to, and the next step still counts.
            }
        }
    }

    public void Dispose()
    {
        configWatcher?.Dispose();
        configWatcher = null;

        clock.Stop();
        editCardExpiry.Stop();
        messageExpiry.Stop();
        copiedExpiry.Stop();
        sentExpiry.Stop();

        hotkeys.Dispose();
        capture.Dispose();
        claim?.Dispose();
        claim = null;
        DropPlayedCopy();

        lock (wavGate)
        {
            try
            {
                wavWriter?.Dispose();
            }
            catch (Exception)
            {
                // A full disk, which has been said. It must not keep the window from closing.
            }

            wavWriter = null;
        }

        lock (clipGate)
        {
            commandClip?.Dispose();
            commandClip = null;
        }

        http.Dispose();
    }

    private static IAudioDeviceEnumerator CreateDeviceEnumerator() =>
        OperatingSystem.IsWindows() ? new WasapiDeviceEnumerator() : new NullAudioDeviceEnumerator();

    private static IAudioCapture CreateCapture() =>
        OperatingSystem.IsWindows() ? new WasapiAudioCapture() : new NullAudioCapture();

    private static IHotkeyService CreateHotkeys() =>
        OperatingSystem.IsWindows() ? new Win32HotkeyService() : new NullHotkeyService();
}
