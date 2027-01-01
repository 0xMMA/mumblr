using System.Collections.Concurrent;
using Mumblr.App.Updates;
using Mumblr.App.ViewModels;
using Mumblr.Core.Audio;
using Mumblr.Core.Commands;
using Mumblr.Core.Config;
using Mumblr.Core.Hotkeys;
using Mumblr.Core.Skills;
using Mumblr.Core.Stt;

namespace Mumblr.App.Tests;

public sealed class FakeEditorHost : IEditorHost
{
    public event Action? TextChanged;

    private string text = string.Empty;

    public string Text
    {
        get => text;
        set
        {
            if (text == value)
                return;

            text = value;
            CaretOffset = value.Length; // like the real host, whose next take starts at the end
            TextChanged?.Invoke();
        }
    }

    public int CaretOffset { get; set; }
    public bool IsReadOnly { get; set; }
    public string? Clipboard { get; private set; }

    /// <summary>Like the real host, the caret ends up after the insert - the next take starts there.</summary>
    public void Insert(int offset, string text)
    {
        var at = Math.Clamp(offset, 0, Text.Length);
        Text = Text.Insert(at, text);
        CaretOffset = at + text.Length;
    }

    /// <summary>The words still being decided on, and where they were drawn.</summary>
    public (int Offset, string Text) Partial { get; private set; }

    public void ShowPartial(int offset, string text) => Partial = (offset, text);

    /// <summary>Stands in for a keystroke: the user editing the buffer, not mumblr writing to it.</summary>
    public void Type(string appended) => Text += appended;

    /// <summary>
    /// A real clipboard write goes through the platform and yields. Returning a completed task
    /// would let a test pass on an ordering the app never actually has.
    /// </summary>
    public async Task<bool> CopyToClipboardAsync(string text)
    {
        await Task.Yield();
        Clipboard = text;
        return true;
    }
}

public sealed class FakeDeviceEnumerator : IAudioDeviceEnumerator
{
    public List<AudioDeviceInfo> Devices { get; } = [new("dev-1", "Yeti")];

    public IReadOnlyList<AudioDeviceInfo> GetCaptureDevices() => Devices;

    public AudioDeviceInfo? Find(string? deviceId) => Devices.FirstOrDefault(d => d.Id == deviceId);
}

public sealed class FakeCapture : IAudioCapture
{
    public event Action<ReadOnlyMemory<byte>>? DataAvailable;
    public event Action<float>? LevelChanged;
    public event Action<Exception>? Failed;

    public bool IsCapturing { get; private set; }
    public List<string> StartedWith { get; } = [];

    /// <summary>Thrown from <see cref="Start"/>, the way a microphone that is in use behaves.</summary>
    public Exception? Refusal { get; set; }

    public void Start(string deviceId)
    {
        if (Refusal is not null)
            throw Refusal;

        StartedWith.Add(deviceId);
        IsCapturing = true;
    }

    public void Stop() => IsCapturing = false;

    /// <summary>The cable. The real one is not capturing any more by the time it says so.</summary>
    public void Fail(Exception ex)
    {
        IsCapturing = false;
        Failed?.Invoke(ex);
    }

    public void Emit(byte[] pcm)
    {
        DataAvailable?.Invoke(pcm);
        LevelChanged?.Invoke(0.25f);
    }

    public void Dispose() => Stop();
}

public sealed class FakeHotkeyService : IHotkeyService
{
    public event Action<HotkeyAction>? Triggered;
    public event Action? CommandKeyDown;
    public event Action? CommandKeyUp;
    public event Action<string>? RegistrationFailed;

    public bool IsSupported => true;
    public HotkeyConfig? Started { get; private set; }
    public int Starts { get; private set; }
    public int Stops { get; private set; }

    /// <summary>What Stop reports. False stands for a hotkey thread that would not go away.</summary>
    public bool StopResult { get; set; } = true;

    /// <summary>When set, Start registers nothing and reports this instead.</summary>
    public string? StartRefusal { get; set; }

    public bool Start(HotkeyConfig config)
    {
        Starts++;

        if (StartRefusal is not null)
        {
            RegistrationFailed?.Invoke(StartRefusal);
            return false;
        }

        Started = config;
        return true;
    }

    public bool Stop()
    {
        Stops++;
        Started = null;
        return StopResult;
    }

    public void Dispose() => Stop();

    public void Trigger(HotkeyAction action) => Triggered?.Invoke(action);
    public void PressCommandKey() => CommandKeyDown?.Invoke();
    public void ReleaseCommandKey() => CommandKeyUp?.Invoke();
}

public sealed class FakeSttEngine : ISttEngine
{
    public SttMode Mode { get; init; } = SttMode.Realtime;
    public bool SupportsPartials => Mode == SttMode.Realtime;

    public event Action<string>? PartialTranscript;
    public event Action<string>? SegmentCommitted;
    public event Action<Exception>? Failed;

    public SttSessionOptions? Options { get; private set; }
    public bool Started { get; private set; }
    public bool Stopped { get; private set; }
    public long PushedBytes { get; private set; }

    /// <summary>Emitted from <see cref="StopAsync"/>, the way the batch backend behaves.</summary>
    public string? TextOnStop { get; set; }

    /// <summary>Thrown from <see cref="StopAsync"/>, the way a rejected batch request behaves.</summary>
    public Exception? FailureOnStop { get; set; }

    /// <summary>Raised from <see cref="StopAsync"/>, which is how the real batch backend says it.</summary>
    public Exception? FailureRaisedOnStop { get; set; }

    /// <summary>Held open to reproduce connecting: a websocket takes its time to come up.</summary>
    public TaskCompletionSource? StartGate { get; set; }

    public async Task StartAsync(SttSessionOptions options, CancellationToken cancellationToken = default)
    {
        Options = options;
        if (StartGate is not null)
            await StartGate.Task.WaitAsync(cancellationToken);

        Started = true;
    }

    public ValueTask PushAudioAsync(ReadOnlyMemory<byte> pcm16, CancellationToken cancellationToken = default)
    {
        PushedBytes += pcm16.Length;
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Held open to reproduce the real pause window: stopping the realtime backend waits for the
    /// last segment, or five seconds. Everything that can start a command is live in there.
    /// </summary>
    public TaskCompletionSource? StopGate { get; set; }

    /// <summary>
    /// As the real ones do. For a stop that is under way when the window closes, which blocks the UI thread
    /// until it is through; everywhere else a test wants to know when it goes on.
    /// </summary>
    public bool StopsOffTheUiThread { get; set; }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (StopGate is not null)
            await StopGate.Task.ConfigureAwait(!StopsOffTheUiThread);

        Stopped = true;
        if (FailureOnStop is not null)
            throw FailureOnStop;

        if (FailureRaisedOnStop is not null)
            Failed?.Invoke(FailureRaisedOnStop);

        if (TextOnStop is { Length: > 0 })
            SegmentCommitted?.Invoke(TextOnStop);
    }

    public void Commit(string text) => SegmentCommitted?.Invoke(text);

    public void Partial(string text) => PartialTranscript?.Invoke(text);

    /// <summary>The realtime backend's own failure path: an error message over an open socket.</summary>
    public void Fail(Exception ex) => Failed?.Invoke(ex);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class FakeSttEngineFactory : ISttEngineFactory
{
    public ConcurrentQueue<FakeSttEngine> Created { get; } = new();
    public FakeSttEngine? Last { get; private set; }
    public string ClipText { get; set; } = "letzten Satz loeschen";
    public Exception? ClipFailure { get; set; }

    /// <summary>Holds the next engine in its connecting phase.</summary>
    public TaskCompletionSource? NextStart { get; set; }

    /// <summary>Holds a transcription open, for as long as nobody cancels it.</summary>
    public TaskCompletionSource? ClipGate { get; set; }

    /// <summary>How much of the spoken command arrived.</summary>
    public int ClipBytes { get; private set; }

    /// <summary>Everything that was handed in to be transcribed in one piece.</summary>
    public List<byte[]> Clips { get; } = [];

    /// <summary>One answer after the other, before <see cref="ClipText"/>.</summary>
    public Queue<string> ClipTexts { get; } = new();

    /// <summary>An answer that depends on what was said, in place of both. May throw.</summary>
    public Func<byte[], string>? ClipAnswer { get; set; }

    public ISttEngine Create(SttMode mode)
    {
        var engine = new FakeSttEngine { Mode = mode, StartGate = NextStart };
        NextStart = null;
        Created.Enqueue(engine);
        Last = engine;
        return engine;
    }

    public IClipTranscriber CreateClipTranscriber() => new FakeClipTranscriber(this);

    private sealed class FakeClipTranscriber(FakeSttEngineFactory owner) : IClipTranscriber
    {
        public async Task<string> TranscribeAsync(byte[] pcm16, SttSessionOptions options, CancellationToken cancellationToken = default)
        {
            owner.ClipBytes = pcm16.Length;
            owner.Clips.Add(pcm16);

            if (owner.ClipFailure is not null)
                throw owner.ClipFailure;

            if (owner.ClipGate is not null)
                await owner.ClipGate.Task.WaitAsync(cancellationToken);

            if (owner.ClipAnswer is not null)
                return owner.ClipAnswer(pcm16);

            return owner.ClipTexts.TryDequeue(out var text) ? text : owner.ClipText;
        }
    }
}

/// <summary>
/// Stands in for a FileSystemWatcher. Every view model these tests build has to be given one:
/// the real watcher would run over a real directory and post events into the dispatcher the tests
/// pump.
/// </summary>
public sealed class NoWatcher : IDisposable
{
    public void Dispose()
    {
    }
}

/// <summary>
/// The shipped two and whatever a test adds. Every view model gets one: the real catalog reads the
/// developer's own ~/.claude, and a test that passes because of a skill installed there is not one.
/// </summary>
public sealed class FakeSkills : ISkillCatalog
{
    public List<SlashCommand> Commands { get; } = [.. ShippedCommands.All];

    public int Reads { get; private set; }

    public IReadOnlyList<SlashCommand> List()
    {
        Reads++;
        return [.. Commands];
    }
}

public sealed class FakeUpdateService : IUpdateService
{
    public UpdateService.UpdateCheck Outcome { get; set; } = UpdateService.UpdateCheck.UpToDate;
    public string? AvailableVersion { get; set; }
    public bool IsWayBack { get; set; }
    public bool RunsPreRelease { get; set; }

    /// <summary>What each check asked for, in order.</summary>
    public List<bool> AskedForPreReleases { get; } = [];

    public bool Applied { get; private set; }
    public int Checks { get; private set; }
    public int ApplyAttempts { get; private set; }

    /// <summary>False stands for a service holding nothing to apply - a check that failed since.</summary>
    public bool ApplyResult { get; set; } = true;

    /// <summary>Percentages to report before answering, the way the real download does.</summary>
    public int[] DownloadProgress { get; set; } = [];

    /// <summary>Held open so a test can look at the window while the check is still running.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public async Task<UpdateService.UpdateCheck> CheckAsync(
        bool preReleases, Action<int>? downloadProgress = null, CancellationToken cancellationToken = default)
    {
        Checks++;
        AskedForPreReleases.Add(preReleases);

        foreach (var percent in DownloadProgress)
            downloadProgress?.Invoke(percent);

        if (Gate is not null)
        {
            try
            {
                await Gate.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return UpdateService.UpdateCheck.Failed;
            }
        }

        return Outcome;
    }

    public bool OtherWindowsAreOpen { get; set; }
    public Exception? ApplyFailure { get; set; }

    /// <summary>The folder the restarted window was told to open.</summary>
    public string? RestartedIn { get; private set; }

    /// <summary>The real one does not come back from here, so what has to be done is done by now.</summary>
    public Action? OnApply { get; set; }

    public bool ApplyAndRestart(string targetDirectory)
    {
        ApplyAttempts++;
        RestartedIn = targetDirectory;
        OnApply?.Invoke();
        if (ApplyFailure is not null)
            throw ApplyFailure;

        Applied = ApplyResult;
        return ApplyResult;
    }
}

public sealed class FakeClaudeRunner : IClaudeCommandRunner
{
    public List<(string Command, string Path)> Calls { get; } = [];
    public Func<string, string, CommandResult>? Behaviour { get; set; }

    /// <summary>For holding a command open while something else is attempted against the UI.</summary>
    public Func<string, string, Task<CommandResult>>? AsyncBehaviour { get; set; }

    /// <summary>Called inside the cancel, where the real one kills the process.</summary>
    public Action? OnCancelled { get; set; }

    /// <summary>What the fake writes into the file, standing in for Claude's edit.</summary>
    public string? FileContentAfterRun { get; set; }

    public async Task<CommandResult> RunAsync(string commandText, string absoluteFilePath, CancellationToken cancellationToken = default)
    {
        Calls.Add((commandText, absoluteFilePath));
        cancellationToken.Register(() => OnCancelled?.Invoke());

        if (AsyncBehaviour is not null)
        {
            var held = await AsyncBehaviour(commandText, absoluteFilePath).WaitAsync(cancellationToken);
            if (FileContentAfterRun is not null)
                File.WriteAllText(absoluteFilePath, FileContentAfterRun);

            return held;
        }

        if (FileContentAfterRun is not null)
            File.WriteAllText(absoluteFilePath, FileContentAfterRun);

        return Behaviour?.Invoke(commandText, absoluteFilePath)
               ?? new CommandResult(true, "Removed the last sentence.", "{}", TimeSpan.FromSeconds(9));
    }
}

public sealed class FakeAttention : Mumblr.App.Attention.IAttentionService
{
    public bool Wanted { get; private set; }
    public int Begins { get; private set; }

    public void Begin()
    {
        Begins++;
        Wanted = true;
    }

    public void End() => Wanted = false;
}

/// <summary>
/// The API key comes from the environment, which the whole process shares. Classes that set it run
/// one after the other: side by side, one's clean-up took the key from the other mid-test.
/// </summary>
[CollectionDefinition(Name)]
public sealed class ApiKeyCollection
{
    public const string Name = "API key";
}

/// <summary>Deletes a test directory that may hold read-only files - Windows refuses those otherwise.</summary>
public static class TestDirectories
{
    public static void Delete(string directory)
    {
        if (!Directory.Exists(directory))
            return;

        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);

        Directory.Delete(directory, recursive: true);
    }
}

public sealed class FakeHerdr : Mumblr.Core.Herdr.IHerdr
{
    /// <summary>Not there unless a test says so: most people do not have it.</summary>
    public bool Installed { get; set; }

    public List<string> Pasted { get; } = [];

    public Mumblr.Core.Herdr.HerdrResult Result { get; set; } = new(true, "Sent to claude in order-service");

    /// <summary>For a machine that takes its time.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public bool IsInstalled() => Installed;

    /// <summary>For a machine that is slow to say which pane it is.</summary>
    public TaskCompletionSource? LookGate { get; set; }

    /// <summary>What was found beforehand, and with it what each paste was given.</summary>
    public List<Mumblr.Core.Herdr.HerdrTarget> Found { get; } = [];
    public List<Mumblr.Core.Herdr.HerdrTarget?> Targets { get; } = [];

    /// <summary>Whether Enter was asked for, paste by paste.</summary>
    public List<bool> Entered { get; } = [];

    public async Task<Mumblr.Core.Herdr.HerdrTarget> FindTargetAsync(CancellationToken cancellationToken = default)
    {
        Found.Add(new());
        var found = Found[^1];
        if (LookGate is not null)
            await LookGate.Task;

        return found;
    }

    public async Task<Mumblr.Core.Herdr.HerdrResult> PasteAsync(string text, Mumblr.Core.Herdr.HerdrTarget? target = null, bool pressEnter = false, CancellationToken cancellationToken = default)
    {
        Targets.Add(target);
        Entered.Add(pressEnter);
        if (Gate is not null)
            await Gate.Task;

        Pasted.Add(text);
        return Result;
    }
}
