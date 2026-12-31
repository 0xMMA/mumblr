using Mumblr.App.Updates;
using Mumblr.Core.Audio;
using Mumblr.Core.Commands;
using Mumblr.Core.Herdr;
using Mumblr.Core.Stt;

namespace Mumblr.Demo;

// The window is the real one. What it talks to is played here: no microphone, no ElevenLabs, no Claude.

internal sealed class Microphones : IAudioDeviceEnumerator
{
    private readonly AudioDeviceInfo device = new("1", "Microphone (Headset)");
    public IReadOnlyList<AudioDeviceInfo> GetCaptureDevices() => [device];
    public AudioDeviceInfo? Find(string? id) => id == "1" ? device : null;
}

internal sealed class Capture : IAudioCapture
{
    public event Action<ReadOnlyMemory<byte>>? DataAvailable;
    public event Action<float>? LevelChanged { add { } remove { } }
    public event Action<Exception>? Failed { add { } remove { } }
    public bool IsCapturing => true;
    public void Start(string deviceId) => DataAvailable?.Invoke(new byte[320]);
    public void Stop() { }
    public void Dispose() { }
}

internal sealed class Speech : ISttEngine, ISttEngineFactory, IClipTranscriber
{
    public SttMode Mode => SttMode.Realtime;
    public bool SupportsPartials => true;
    public event Action<string>? PartialTranscript;
    public event Action<string>? SegmentCommitted;
    public event Action<Exception>? Failed { add { } remove { } }
    public Task StartAsync(SttSessionOptions options, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public ValueTask PushAudioAsync(ReadOnlyMemory<byte> pcm, CancellationToken cancellationToken = default) => default;
    public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public ValueTask DisposeAsync() => default;

    public void Hear(string text) => PartialTranscript?.Invoke(text);
    public void Write(string text) => SegmentCommitted?.Invoke(text);

    public ISttEngine Create(SttMode mode) => this;
    public IClipTranscriber CreateClipTranscriber() => this;
    public Task<string> TranscribeAsync(byte[] pcm, SttSessionOptions options, CancellationToken cancellationToken = default) => Task.FromResult("");
}

internal sealed class Claude(Sample sample) : IClaudeCommandRunner
{
    public TaskCompletionSource Answer { get; private set; } = new();

    public async Task<CommandResult> RunAsync(string command, string file, CancellationToken cancellationToken = default)
    {
        await Answer.Task.WaitAsync(cancellationToken);
        Answer = new();
        await File.WriteAllTextAsync(file, sample.Prompt, cancellationToken);
        return new CommandResult(true, sample.Summary, "", TimeSpan.FromSeconds(10), "claude-opus-5-6");
    }
}

internal sealed class NoUpdates : IUpdateService
{
    public string? AvailableVersion => null;
    public bool IsWayBack => false;
    public bool RunsPreRelease => false;
    public bool OtherWindowsAreOpen => false;
    public bool ApplyAndRestart(string directory) => false;
    public Task<UpdateService.UpdateCheck> CheckAsync(bool preReleases, Action<int>? progress = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(UpdateService.UpdateCheck.UpToDate);
}

internal sealed class Herdr(bool installed) : IHerdr
{
    public bool IsInstalled() => installed;
    public string? Pasted { get; private set; }
    public bool Entered { get; private set; }

    public Task<HerdrTarget> FindTargetAsync(CancellationToken cancellationToken = default) => Task.FromResult(new HerdrTarget());

    public Task<HerdrResult> PasteAsync(string text, HerdrTarget? target = null, bool pressEnter = false, CancellationToken cancellationToken = default)
    {
        (Pasted, Entered) = (text, pressEnter);
        return Task.FromResult(new HerdrResult(true, "Sent to claude in web-shop"));
    }
}

internal sealed class NoWatcher : IDisposable
{
    public void Dispose() { }
}
