using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Mumblr.App.Views.Controls;

/// <summary>
/// The last few seconds of the microphone, newest on the right. It answers the one question a
/// recorder has to answer without being asked - can it hear me - and a bar that only shows this
/// instant answers it badly: a flat stretch is a wrong microphone, a pause is a pause.
///
/// The shapes are the app icon's: at rest a row of dots, and speech stretches them into pills.
/// </summary>
public sealed class LevelTrace : Control
{
    public static readonly StyledProperty<double> LevelProperty = AvaloniaProperty.Register<LevelTrace, double>(nameof(Level));

    public static readonly StyledProperty<bool> IsActiveProperty = AvaloniaProperty.Register<LevelTrace, bool>(nameof(IsActive));

    public static readonly StyledProperty<IBrush?> RestBrushProperty = AvaloniaProperty.Register<LevelTrace, IBrush?>(nameof(RestBrush));

    public static readonly StyledProperty<IBrush?> TraceBrushProperty = AvaloniaProperty.Register<LevelTrace, IBrush?>(nameof(TraceBrush));

    private const double BarWidth = 3;
    private const double Pitch = 7;

    /// <summary>Wider than any screen needs; a window that grows mid-take shows what it had.</summary>
    private readonly double[] samples = new double[1024];
    private readonly DispatcherTimer sampler;
    private int head;

    static LevelTrace() => AffectsRender<LevelTrace>(IsActiveProperty, RestBrushProperty, TraceBrushProperty);

    public LevelTrace()
    {
        // Its own beat, not the capture's: buffers arrive in bursts and stop arriving when the
        // microphone does, and either would make the trace say something about the driver.
        sampler = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        sampler.Tick += (_, _) => Push(Level);
    }

    /// <summary>0 to 1.</summary>
    public double Level
    {
        get => GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public IBrush? RestBrush
    {
        get => GetValue(RestBrushProperty);
        set => SetValue(RestBrushProperty, value);
    }

    public IBrush? TraceBrush
    {
        get => GetValue(TraceBrushProperty);
        set => SetValue(TraceBrushProperty, value);
    }

    internal void Push(double level)
    {
        head = (head + 1) % samples.Length;
        samples[head] = Math.Clamp(level, 0, 1);
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property != IsActiveProperty)
            return;

        if (IsActive)
        {
            // A new take starts on a clean line; what the last one sounded like is over.
            Array.Clear(samples);
            sampler.Start();
        }
        else
        {
            sampler.Stop();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        sampler.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context)
    {
        var (width, height) = (Bounds.Width, Bounds.Height);
        var count = (int)((width - BarWidth) / Pitch) + 1;

        for (var i = 0; i < count && i < samples.Length; i++)
        {
            var level = IsActive ? samples[(head - i + samples.Length) % samples.Length] : 0;

            // Loudness is heard as a ratio, so quiet speech has to be visible as speech.
            var bar = BarWidth + (height - BarWidth) * Math.Sqrt(level);
            var x = width - BarWidth - i * Pitch;

            context.DrawRectangle(
                level > 0 ? TraceBrush : RestBrush,
                null,
                new RoundedRect(new Rect(x, (height - bar) / 2, BarWidth, bar), BarWidth / 2));
        }
    }
}
