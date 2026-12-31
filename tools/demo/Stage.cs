using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Mumblr.Demo;

/// <summary>
/// Draws what a headless window does not have: the frame Windows puts around it, and for the clip the terminal
/// beside it, a pointer and the caption. Everything is measured in the window's own units.
/// </summary>
internal sealed class Stage(double scale, Layout layout)
{
    public const float CaptionHeight = 32;

    private static readonly SKColor Frame = new(0x20, 0x20, 0x20);
    private static readonly SKColor FrameLine = new(0x4A, 0x4A, 0x4D);
    private static readonly SKColor FrameInk = new(0xF2, 0xF2, 0xF2);

    private readonly float scale = (float)scale;
    private readonly SKImage icon = SKImage.FromEncodedData(AssetLoader.Open(new Uri("avares://mumblr/Assets/mumblr.png")));
    private readonly SKTypeface sans = Font("IBMPlexSans-Regular");
    private readonly SKTypeface sansMedium = Font("IBMPlexSans-Medium");
    private readonly SKTypeface mono = SKTypeface.FromFamilyName("DejaVu Sans Mono") is { FamilyName: "DejaVu Sans Mono" } found
        ? found
        : throw new InvalidOperationException("The terminal is drawn in DejaVu Sans Mono, which is not installed here.");

    private static SKTypeface Font(string name) =>
        SKTypeface.FromStream(AssetLoader.Open(new Uri($"avares://mumblr/Assets/Fonts/Regular/{name}.ttf")));

    public static SKImage Pixels(WriteableBitmap bitmap)
    {
        using var locked = bitmap.Lock();
        var type = locked.Format == PixelFormat.Rgba8888 ? SKColorType.Rgba8888 : SKColorType.Bgra8888;
        var info = new SKImageInfo(locked.Size.Width, locked.Size.Height, type, SKAlphaType.Premul);
        return SKImage.FromPixelCopy(info, locked.Address, locked.RowBytes);
    }

    private SKSurface Surface(float width, float height)
    {
        var surface = SKSurface.Create(new SKImageInfo((int)(width * scale), (int)(height * scale), SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Scale(scale);
        return surface;
    }

    /// <summary>One window with its frame, on nothing: the page it is shown on can be white or dark.</summary>
    public SKImage Still(SKImage window, string title)
    {
        const float margin = 1;
        var (width, height) = (window.Width / scale, window.Height / scale);
        using var surface = Surface(width + 2 * margin, height + CaptionHeight + 2 * margin);
        DrawWindow(surface.Canvas, margin, margin, width, height, title, icon, canvas => canvas.DrawImage(window, SKRect.Create(0, 0, width, height)));
        return surface.Snapshot();
    }

    /// <summary>Windows without a frame, one below the other. Windows 11 rounds them all the same.</summary>
    public SKImage Rows(IReadOnlyList<SKImage> windows)
    {
        const float margin = 1, gap = 12;
        var (width, height) = (windows[0].Width / scale, windows[0].Height / scale);
        using var surface = Surface(width + 2 * margin, windows.Count * (height + gap) - gap + 2 * margin);
        for (var i = 0; i < windows.Count; i++)
            DrawRow(surface.Canvas, windows[i], SKRect.Create(margin, margin + i * (height + gap), width, height));

        return surface.Snapshot();
    }

    private static void DrawRow(SKCanvas canvas, SKImage window, SKRect place)
    {
        var outline = new SKRoundRect(place, 8);
        canvas.Save();
        canvas.ClipRoundRect(outline, antialias: true);
        canvas.DrawImage(window, place);
        canvas.Restore();
        using var border = new SKPaint { Color = FrameLine, IsAntialias = true, IsStroke = true, StrokeWidth = 1 };
        canvas.DrawRoundRect(outline, border);
    }

    private static readonly SKSamplingOptions Smooth = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    public SKImage Scene(SKImage window, string title, bool isRow, Terminal terminal, Pointer pointer, Caption caption)
    {
        using var surface = Surface(Layout.Width, layout.Height);
        var canvas = surface.Canvas;
        canvas.DrawImage(desktop ??= Desktop(), SKRect.Create(0, 0, Layout.Width, layout.Height));
        DrawWindow(canvas, layout.Terminal.Left, layout.Terminal.Top, layout.Terminal.Width, layout.Terminal.Height - CaptionHeight, terminal.Title, null, terminal.Active ? 1 : 0.6f,
            inner => DrawTerminal(inner, terminal));
        if (isRow)
        {
            Shadow(canvas, layout.Row);
            DrawRow(canvas, window, layout.Row);
        }
        else
        {
            Shadow(canvas, layout.Window);
            DrawWindow(canvas, layout.Window.Left, layout.Window.Top, layout.Window.Width, layout.Window.Height - CaptionHeight, title, icon, terminal.Active ? 0.6f : 1,
                inner => inner.DrawImage(window, SKRect.Create(0, 0, layout.Window.Width, layout.Window.Height - CaptionHeight)));
        }

        DrawCaption(canvas, caption);
        DrawPointer(canvas, pointer);
        return surface.Snapshot();
    }

    private SKImage? desktop;

    /// <summary>What never changes, drawn once: the blur takes longer than a frame has.</summary>
    private SKImage Desktop()
    {
        using var surface = Surface(Layout.Width, layout.Height);
        using var wall = new SKPaint();
        wall.Shader = SKShader.CreateLinearGradient(new(0, 0), new(Layout.Width, layout.Height), [new(0x3B, 0x4F, 0x66), new(0x22, 0x2C, 0x3A)], SKShaderTileMode.Clamp);
        surface.Canvas.DrawRect(0, 0, Layout.Width, layout.Height, wall);
        Shadow(surface.Canvas, layout.Terminal);
        return surface.Snapshot();
    }

    private static void Shadow(SKCanvas canvas, SKRect window)
    {
        using var paint = new SKPaint { Color = new(0, 0, 0, 110), IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 14) };
        canvas.DrawRoundRect(SKRect.Create(window.Left, window.Top + 8, window.Width, window.Height), 8, 8, paint);
    }

    private void DrawWindow(SKCanvas canvas, float x, float y, float width, float height, string title, SKImage? image, Action<SKCanvas> content) =>
        DrawWindow(canvas, x, y, width, height, title, image, 1, content);

    /// <summary>The frame of Windows 11 in its dark colours: 32 high, three buttons of 46, corners of 8.</summary>
    private void DrawWindow(SKCanvas canvas, float x, float y, float width, float height, string title, SKImage? image, float ink, Action<SKCanvas> content)
    {
        canvas.Save();
        canvas.Translate(x, y);
        var outline = new SKRoundRect(SKRect.Create(0, 0, width, height + CaptionHeight), 8);

        canvas.Save();
        canvas.ClipRoundRect(outline, antialias: true);
        using (var fill = new SKPaint { Color = Frame })
            canvas.DrawRect(0, 0, width, CaptionHeight, fill);

        var left = 12f;
        if (image is not null)
        {
            canvas.DrawImage(image, SKRect.Create(left, 8, 16, 16), Smooth);
            left += 24;
        }

        using var text = new SKPaint { Color = FrameInk.WithAlpha((byte)(255 * ink)), IsAntialias = true };
        using var font = new SKFont(sans, 12) { Subpixel = true };
        if (title.StartsWith('\u25CF'))
        {
            // The dot of a running recording. Windows has it in its own font, this one does not.
            canvas.DrawCircle(left + 4, 16.5f, 3.6f, text);
            (title, left) = (title[1..].TrimStart(), left + 12);
        }

        canvas.DrawText(title, left, 20.5f, font, text);

        using var line = new SKPaint { Color = text.Color, IsAntialias = true, IsStroke = true, StrokeWidth = 1 };
        var middle = CaptionHeight / 2 + 0.5f;
        float Button(int fromRight) => width - 46 * fromRight + 23;
        canvas.DrawLine(Button(3) - 5, middle, Button(3) + 5, middle, line);
        canvas.DrawRoundRect(SKRect.Create(Button(2) - 4.5f, middle - 5, 9, 9), 1.5f, 1.5f, line);
        canvas.DrawLine(Button(1) - 4.75f, middle - 4.75f, Button(1) + 4.75f, middle + 4.75f, line);
        canvas.DrawLine(Button(1) - 4.75f, middle + 4.75f, Button(1) + 4.75f, middle - 4.75f, line);

        canvas.Translate(0, CaptionHeight);
        content(canvas);
        canvas.Restore();

        using var border = new SKPaint { Color = FrameLine, IsAntialias = true, IsStroke = true, StrokeWidth = 1 };
        canvas.DrawRoundRect(outline, border);
        canvas.Restore();
    }

    /// <summary>Nobody's terminal and nobody's agent. It is there to show where the text goes.</summary>
    private void DrawTerminal(SKCanvas canvas, Terminal terminal)
    {
        var (width, height) = (layout.Terminal.Width, layout.Terminal.Height - CaptionHeight);
        const float size = 12, row = 16.5f, left = 16;
        using var paint = new SKPaint { Color = new(0x0F, 0x11, 0x15), IsAntialias = true };
        canvas.DrawRect(0, 0, width, height, paint);
        using var font = new SKFont(mono, size) { Subpixel = true };
        var letter = font.MeasureText("0");
        var y = 30f;

        void Write(string text, float x, SKColor color)
        {
            paint.Color = color;
            canvas.DrawText(text, x, y, font, paint);
        }

        SKColor ink = new(0xD6, 0xDA, 0xE0), dim = new(0x7D, 0x85, 0x91), green = new(0x7F, 0xC0, 0x8A);
        Write("web-shop", left, green);
        Write("> agent", left + 9 * letter, ink);
        y += row * 1.6f;
        Write("Ready. What should I work on?", left, dim);
        y += row * 1.6f;

        var lines = Wrap(terminal.Text, (int)((width - 2 * left - 3.5f * letter) / letter));
        var box = SKRect.Create(left - 4, y - row, width - 2 * left + 8, lines.Count * row + 13);
        if (!terminal.Sent)
        {
            using var line = new SKPaint { Color = terminal.Active ? new(0x8A, 0x93, 0xA0) : new(0x3A, 0x40, 0x4A), IsAntialias = true, IsStroke = true, StrokeWidth = 1 };
            canvas.DrawRoundRect(box, 6, 6, line);
        }

        y += 3;
        for (var i = 0; i < lines.Count; i++, y += row)
        {
            if (i == 0)
                Write(">", left + 6, dim);
            Write(lines[i], left + 6 + 2 * letter, terminal.Sent ? dim : ink);
            if (i == lines.Count - 1 && terminal is { Sent: false, Active: true, CaretIsOn: true })
            {
                paint.Color = ink;
                canvas.DrawRect(left + 6 + (2 + lines[i].Length) * letter, y - 11, letter, 14, paint);
            }
        }

        if (terminal.Sent)
        {
            y += row * 0.8f;
            Write(terminal.Answer, left, green);
        }
    }

    private static List<string> Wrap(string text, int width)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > width)
                {
                    lines.Add(line);
                    line = "  " + word;
                }
                else
                {
                    line = line.Length == 0 ? word : $"{line} {word}";
                }
            }

            lines.Add(line);
        }

        return lines;
    }

    private void DrawCaption(SKCanvas canvas, Caption caption)
    {
        if (caption.Opacity <= 0)
            return;

        using var words = new SKFont(sansMedium, 19) { Subpixel = true };
        using var caps = new SKFont(sansMedium, 17) { Subpixel = true };
        const float gap = 9, pad = 12;
        float Cap(string key) => Math.Max(34, caps.MeasureText(key) + 2 * pad);

        var width = caption.Keys.Sum(key => Cap(key) + gap) + (caption.Keys.Length > 0 ? 5 : 0) + words.MeasureText(caption.Text);
        var x = (Layout.Width - width) / 2;
        var middle = layout.CaptionMiddle;
        var alpha = (byte)(255 * caption.Opacity);
        using var paint = new SKPaint { IsAntialias = true };

        foreach (var key in caption.Keys)
        {
            var rect = SKRect.Create(x, middle - 17, Cap(key), 34);
            paint.Color = new SKColor(0x12, 0x16, 0x1C).WithAlpha(alpha);
            canvas.DrawRoundRect(SKRect.Create(rect.Left, rect.Top + 2, rect.Width, rect.Height), 7, 7, paint);
            paint.Color = new SKColor(0x3E, 0x47, 0x54).WithAlpha(alpha);
            canvas.DrawRoundRect(rect, 7, 7, paint);
            paint.Color = SKColors.White.WithAlpha(alpha);
            canvas.DrawText(key, rect.MidX, middle + 6, SKTextAlign.Center, caps, paint);
            x += rect.Width + gap;
        }

        x += caption.Keys.Length > 0 ? 5 : 0;
        paint.Color = new SKColor(0xF1, 0xF4, 0xF8).WithAlpha(alpha);
        canvas.DrawText(caption.Text, x, middle + 6.5f, words, paint);
    }

    private static void DrawPointer(SKCanvas canvas, Pointer pointer)
    {
        if (pointer.Click is > 0 and < 1)
        {
            using var ring = new SKPaint { Color = SKColors.White.WithAlpha((byte)(220 * (1 - pointer.Click))), IsAntialias = true, IsStroke = true, StrokeWidth = 2 };
            canvas.DrawCircle(pointer.X, pointer.Y, 6 + 14 * pointer.Click, ring);
        }

        using var arrow = SKPath.ParseSvgPathData("M0 0 L0 17.5 L4.2 13.7 L6.9 19.9 L9.6 18.7 L7 12.7 L12.6 12.3 Z");
        canvas.Save();
        canvas.Translate(pointer.X, pointer.Y);
        using var fill = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var edge = new SKPaint { Color = SKColors.Black, IsAntialias = true, IsStroke = true, StrokeWidth = 1.2f, StrokeJoin = SKStrokeJoin.Round };
        canvas.DrawPath(arrow, fill);
        canvas.DrawPath(arrow, edge);
        canvas.Restore();
    }
}

/// <summary>Where things are in a clip.</summary>
/// <param name="Row">The window in Zen mode.</param>
internal sealed record Layout(float Height, SKRect Terminal, SKRect Window, SKRect Row = default)
{
    public const float Width = 1040;

    /// <summary>The window has a place of its own, as it is meant to.</summary>
    public static readonly Layout Beside = new(760, SKRect.Create(28, 28, 520, 656), SKRect.Create(572, 28, 440, 656));

    /// <summary>The terminal has the whole screen, and whatever is in front covers a part of it.</summary>
    public static readonly Layout InFront = new(600, SKRect.Create(28, 28, 984, 496), SKRect.Create(556, 50, 440, 456), SKRect.Create(676, 454, 320, 54));

    public float CaptionMiddle => Height - 38;
}

internal readonly record struct Pointer(float X, float Y, float Click);

internal readonly record struct Caption(string[] Keys, string Text, float Opacity);

internal readonly record struct Terminal(string Title, string Text, string Answer, bool Active, bool Sent, bool CaretIsOn);
