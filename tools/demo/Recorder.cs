using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Mumblr.App.Hotkeys;
using Mumblr.App.ViewModels;
using Mumblr.App.Views;
using Mumblr.App.Views.Controls;
using Mumblr.Core.Config;
using Mumblr.Core.Skills;
using SkiaSharp;

namespace Mumblr.Demo;

/// <summary>Works the real window the way a user does, and keeps what it looks like meanwhile.</summary>
internal sealed class Recorder : IDisposable
{
    private readonly string root;
    private readonly Random random = new(3);
    private readonly Sample sample;
    private readonly LevelTrace trace;

    public Recorder(Sample sample, string output, double scale, double height, bool herdr = false, bool pinned = false)
    {
        this.sample = sample;
        // In there and not in the temp folder: whoever clears the one up has the other gone too.
        root = Path.Combine(output, Path.GetRandomFileName());
        var workspace = Path.Combine(root, "web-shop");
        Directory.CreateDirectory(workspace);
        var store = new ConfigStore(Path.Combine(root, "config.json"));
        var config = store.Load();
        config.MicrophoneDeviceId = "1";
        config.AlwaysOnTop = pinned;
        store.Save(config);

        Claude = new(sample);
        Stage = new(scale);
        Window = new() { Width = Layout.Window.Width, Height = height };
        ViewModel = new(workspace, Window, store, new Microphones(), new Capture(), new NullHotkeyService(), Claude, Speech, new NoUpdates(),
            // Examples, never the skills of whoever runs this: the menu is in the picture.
            skills: new SkillCatalog(sample.ClaudeDirectory), fileWatcherFactory: (_, _, _) => new NoWatcher(), herdr: Herdr = new Herdr(herdr));
        Window.DataContext = ViewModel;
        Window.Show();
        Window.SetRenderScaling(scale);
        ViewModel.Initialize();
        trace = Window.FindControl<LevelTrace>("Trace")!;
    }

    public Stage Stage { get; }
    public Speech Speech { get; } = new();
    public Claude Claude { get; }
    public Herdr Herdr { get; }
    public MainWindow Window { get; }
    public MainViewModel ViewModel { get; }

    public void Dispose()
    {
        reel = null;
        Window.Close();
        Directory.Delete(root, recursive: true);
    }

    // ---------------------------------------------------------------- stills

    public async Task SettleAsync()
    {
        for (var i = 0; i < 15; i++)
        {
            await Task.Delay(20);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    public async Task StillAsync(string path)
    {
        await SettleAsync();
        using var window = Stage.Pixels(Window.CaptureRenderedFrame()!);
        using var still = Stage.Still(window, Window.Title!);
        Save(still, path);
    }

    public void Voice(int levels)
    {
        for (var i = 0; i < levels; i++)
        {
            if (heard++ % 9 == 0)
                loudness = random.NextDouble() < 0.25 ? 0.01 : 0.15 + random.NextDouble() * 0.6;
            trace.Push(loudness * (0.35 + 0.65 * random.NextDouble()));
        }
    }

    private int heard;
    private double loudness;

    private static void Save(SKImage image, string path)
    {
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(path);
        data.SaveTo(file);
    }

    // ---------------------------------------------------------------- the clip

    private const int FramesPerSecond = 15;
    private string? reel;
    private TaskCompletionSource? cut;
    private readonly Stopwatch sinceLast = new();
    private readonly List<(double Due, TaskCompletionSource Done)> waiting = [];
    private readonly List<Task> writing = [];
    private readonly List<object> frames = [];
    private Pointer pointer = new(860, 470, 0);
    private double clickedAt = -10;
    private Caption caption = new([], "", 0);
    private double captionSince;
    private string terminal = "Terminal", pasted = "", answer = "Reading src/checkout ...";
    private bool terminalIsActive, sent, speaking;

    /// <summary>Talk, shape it with /prompt, copy it, paste it where the agent waits.</summary>
    public async Task ClipAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        await SettleAsync();
        reel = directory;

        await WaitAsync(500);
        Say([], "Say what you want");
        await ClickAsync("RecordButton");
        speaking = true;
        await WaitAsync(250);
        foreach (var sentence in sample.Spoken)
            await SpeakAsync(sentence);
        await WaitAsync(350);
        speaking = false;
        await ClickAsync("RecordButton", 380);
        await WaitAsync(500);

        await ClickAsync("Composer");
        Say(["/prompt"], "Claude turns it into a prompt");
        foreach (var letter in "/prompt")
        {
            Window.KeyTextInput(letter.ToString());
            await WaitAsync(letter == '/' ? 650 : 95);
        }

        await WaitAsync(350);
        Say(["/prompt", "Enter"], "Claude turns it into a prompt");
        Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await WaitAsync(1700);
        Claude.Answer.SetResult();
        await WaitAsync(3000);

        Say([], "Copy it");
        await ClickAsync("CopyButton", 700);
        await WaitAsync(600);
        await GlideAsync(300, 420, 650);
        clickedAt = Now;
        terminalIsActive = true;
        await WaitAsync(300);
        Say(["Ctrl", "V"], "Paste it into your agent");
        await WaitAsync(450);
        pasted = await Window.Clipboard!.TryGetTextAsync() ?? throw new InvalidOperationException("Copy has copied nothing.");
        await WaitAsync(1900);
        Say(["Enter"], "Paste it into your agent");
        await WaitAsync(350);
        sent = true;
        await WaitAsync(2600);
        await CutAsync();
    }

    /// <summary>The short way for somebody who works in herdr: one click ends the take and takes it over there.</summary>
    public async Task HerdrClipAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        (terminal, answer) = ("herdr", "Running the migration test ...");
        ViewModel.ShowHerdr = _ => terminalIsActive = true;
        await ViewModel.HerdrSearch;
        await SettleAsync();
        reel = directory;

        await WaitAsync(500);
        Say([], "Say what you want");
        await ClickAsync("RecordButton");
        speaking = true;
        await WaitAsync(250);
        await SpeakAsync(Errand[0]);
        await SpeakAsync(Errand[1]);
        await WaitAsync(300);

        Say([], "One click: stop, send, go there");
        await ClickAsync("HerdrButton", 600);
        speaking = false;
        pasted = Herdr.Pasted ?? throw new InvalidOperationException("Nothing has arrived in herdr.");
        await WaitAsync(1900);
        Say(["Enter"], "The only key you press");
        await WaitAsync(700);
        sent = true;
        await WaitAsync(2600);
        await CutAsync();
    }

    public static readonly string[] Errand =
    [
        "The build is green again.",
        "Have a look at why the migration test takes forty seconds, and don't touch the migrations themselves.",
    ];

    private async Task CutAsync()
    {
        // Between two frames. Taking one runs whatever is waiting, so the scene could otherwise end, and its
        // window be closed, in the middle of it.
        var directory = reel!;
        cut = new();
        await cut.Task;
        await Task.WhenAll(writing);
        await File.WriteAllTextAsync(Path.Combine(directory, "frames.json"), JsonSerializer.Serialize(new { frames, end = Now }));
    }

    /// <summary>
    /// The time in the scene. It goes by frames and not by the clock, so a frame that takes long to draw does not
    /// make the pointer jump.
    /// </summary>
    private double Now => frames.Count / (double)FramesPerSecond;

    private Task WaitAsync(int milliseconds)
    {
        var done = new TaskCompletionSource();
        waiting.Add((Now + milliseconds / 1000.0, done));
        return done.Task;
    }

    /// <summary>
    /// Takes the next frame when it is due. Called from the main loop and not by the dispatcher: a key sent to a
    /// headless window waits until nothing is queued any more, and a camera that queues itself never lets it.
    /// </summary>
    public void Film()
    {
        if (cut is not null)
        {
            reel = null;
            cut.TrySetResult();
        }

        // Not faster than the clock either: the countdown on the card and the time of the take are the app's own.
        if (reel is not { } directory || (sinceLast.IsRunning && sinceLast.Elapsed.TotalSeconds < 1.0 / FramesPerSecond))
            return;

        sinceLast.Restart();

        if (speaking)
            Voice(3);

        var at = Now;
        using var window = Stage.Pixels(Window.CaptureRenderedFrame()!);
        var picture = Stage.Scene(window, Window.Title!, new(terminal, pasted, answer, terminalIsActive, sent, at % 1.06 < 0.53),
            pointer with { Click = (float)((at - clickedAt) / 0.4) },
            caption with { Opacity = (float)Math.Clamp((at - captionSince) / 0.18, 0, 1) });
        var name = $"{frames.Count:0000}.png";
        frames.Add(new { file = name, t = at });
        writing.Add(Task.Run(() =>
        {
            using (picture)
                Save(picture, Path.Combine(directory, name));
        }));

        foreach (var wait in waiting.Where(wait => wait.Due <= Now + 0.001).ToList())
        {
            waiting.Remove(wait);
            wait.Done.SetResult();
        }
    }

    private void Say(string[] keys, string text)
    {
        // The same words with another key stay; only new ones fade in.
        if (caption.Text != text)
            captionSince = Now;
        caption = new(keys, text, 0);
    }

    private async Task SpeakAsync(string sentence)
    {
        var words = sentence.Split(' ');
        for (var i = 1; i <= words.Length; i += 2)
        {
            Speech.Hear(string.Join(" ", words.Take(i)));
            await WaitAsync(125);
        }

        Speech.Hear(sentence);
        await WaitAsync(180);
        Speech.Write(sentence);
        await WaitAsync(120);
    }

    private async Task ClickAsync(string control, int milliseconds = 550)
    {
        var target = Window.FindControl<Control>(control) ?? throw new InvalidOperationException($"There is no {control} any more.");
        var middle = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), Window)!.Value;
        await GlideAsync(Layout.Window.Left + (float)middle.X, Layout.Window.Top + Stage.CaptionHeight + (float)middle.Y, milliseconds);
        await WaitAsync(90);
        clickedAt = Now;
        Window.MouseDown(middle, MouseButton.Left);
        await WaitAsync(60);
        Window.MouseUp(middle, MouseButton.Left);
    }

    private async Task GlideAsync(float x, float y, int milliseconds)
    {
        var (from, start) = (pointer, Now);
        for (double t = 0; t < 1;)
        {
            await WaitAsync(1);
            t = Math.Min(1, (Now - start) * 1000 / milliseconds);
            var eased = (float)(t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2);
            pointer = new(from.X + (x - from.X) * eased, from.Y + (y - from.Y) * eased, 0);
            Window.MouseMove(new Point(pointer.X - Layout.Window.Left, pointer.Y - Layout.Window.Top - Stage.CaptionHeight));
        }
    }
}
