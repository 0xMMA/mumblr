using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Mumblr.Core.Config;

namespace Mumblr.App.Config;

/// <summary>
/// Where the window was when it was last closed. It is meant to stand beside a terminal, and a
/// sidebar that opens somewhere else every time has to be put back every time.
///
/// A file of its own rather than a part of config.json: every open window watches that one, and
/// closing a window is not a settings change anybody else needs to hear about.
/// </summary>
internal sealed record WindowPlacement(int X, int Y, double Width, double Height, bool Maximized = false)
{
    /// <summary>A strip of the title bar this wide has to be on a screen, or there is nothing to drag the window by.</summary>
    private const int Handle = 80;

    /// <summary>What Windows puts above the content, roughly. Only ever used to make a window smaller.</summary>
    private const int TitleBar = 32;

    public static void Remember(Window window)
    {
        var file = Path.Combine(Path.GetDirectoryName(ConfigStore.Default().ConfigPath) ?? string.Empty, "window.json");
        var place = Load(file);

        place?.ApplyTo(window, OthersAreRunning());

        // Followed while it is open and not asked for at the end: a maximized window no longer knows
        // where it would go back to. Posted, because the move that maximizing makes is reported before
        // the state that explains it.
        void Follow() => Dispatcher.UIThread.Post(() =>
        {
            if (window is { IsVisible: true, WindowState: WindowState.Normal })
                place = new WindowPlacement(window.Position.X, window.Position.Y, window.ClientSize.Width, window.ClientSize.Height);
        }, DispatcherPriority.Background);

        window.Opened += (_, _) => Follow();
        window.PositionChanged += (_, _) => Follow();
        window.Resized += (_, _) => Follow();

        window.Closing += (_, _) => (place is null ? null : place with { Maximized = window.WindowState == WindowState.Maximized })?.Save(file);
    }

    internal void ApplyTo(Window window, bool sizeOnly)
    {
        var screens = window.Screens.All.Select(screen => (Area: screen.WorkingArea, screen.Scaling)).ToList();
        var there = screens.Where(screen => IsReachable([screen.Area])).ToList();

        // One window per repository is the way this is used, and a second one exactly on top of the
        // first would look like the first. That one goes where the system puts it.
        var goesThere = !sizeOnly && there.Count > 0;

        var target = goesThere ? there : screens;
        var fitting = target.Count > 0 ? FittedTo(target[0].Area, target[0].Scaling) : this;

        window.Width = Math.Max(fitting.Width, window.MinWidth);
        window.Height = Math.Max(fitting.Height, window.MinHeight);

        if (!goesThere)
            return;

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = new PixelPoint(fitting.X, fitting.Y);

        if (Maximized)
            window.WindowState = WindowState.Maximized;
    }

    /// <summary>
    /// As high as a large monitor, it would open on a laptop with the command field below the edge.
    /// Only the size is cut to the screen; hanging over its side is where somebody put it.
    /// </summary>
    /// <param name="area">In pixels, like the position.</param>
    /// <param name="scaling">Pixels to one unit of the size.</param>
    internal WindowPlacement FittedTo(PixelRect area, double scaling)
    {
        var height = area.Height / scaling - TitleBar;
        var fitted = this with { Width = Math.Min(Width, area.Width / scaling), Height = Math.Min(Height, height) };

        return fitted.Height < Height ? fitted with { Y = area.Y } : fitted;
    }

    /// <summary>The monitor it stood on may be gone.</summary>
    internal bool IsReachable(IEnumerable<PixelRect> screens)
    {
        var titleBar = new PixelRect(X, Y, Math.Max((int)Width, Handle), 30);

        return screens.Any(screen => screen.Intersect(titleBar) is { Width: >= Handle, Height: > 0 });
    }

    internal static WindowPlacement? Load(string file)
    {
        try
        {
            return File.Exists(file) && JsonSerializer.Deserialize<WindowPlacement>(File.ReadAllText(file)) is { Width: > 0, Height: > 0 } placement
                ? placement
                : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal void Save(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(this));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The window opens somewhere else next time. Not worth a word on the way out.
        }
    }

    private static bool OthersAreRunning()
    {
        using var self = Process.GetCurrentProcess();
        var all = Process.GetProcessesByName(self.ProcessName);

        foreach (var process in all)
            process.Dispose();

        return all.Length > 1;
    }
}
