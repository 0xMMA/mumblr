using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Mumblr.App.Views;
using Mumblr.Core.Config;

namespace Mumblr.App.Config;

/// <summary>In pixels, like everything Windows says about where a window is.</summary>
internal readonly record struct ScreenPoint(int X, int Y);

/// <summary>
/// Where the window was when it was last closed. It is meant to stand beside a terminal, and a
/// sidebar that opens somewhere else every time has to be put back every time.
///
/// A file of its own rather than a part of config.json: every open window watches that one, and
/// closing a window is not a settings change anybody else needs to hear about.
/// </summary>
/// <param name="Zen">Where the row of Zen mode stands, once it has stood anywhere.</param>
/// <param name="InZen">It was closed as that row.</param>
internal sealed record WindowPlacement(
    int X, int Y, double Width, double Height, bool Maximized = false, ScreenPoint? Zen = null, bool InZen = false)
{
    /// <summary>A strip of the title bar this wide has to be on a screen, or there is nothing to drag the window by.</summary>
    private const int Handle = 80;

    /// <summary>What Windows puts above the content, roughly. Only ever used to make a window smaller.</summary>
    private const int TitleBar = 32;

    /// <summary>Puts the window where it was and writes it down when it closes. True when it was a row at the end.</summary>
    public static bool Remember(MainWindow window)
    {
        var file = Path.Combine(Path.GetDirectoryName(ConfigStore.Default().ConfigPath) ?? string.Empty, "window.json");
        var place = Load(file);
        var isTheOnlyOne = !OthersAreRunning();

        place?.ApplyTo(window, sizeOnly: !isTheOnlyOne);
        window.Shape.Full = place;
        window.Shape.Zen = place?.Zen;
        window.Shape.OtherRows = OtherRows;

        window.Closing += (_, _) => window.Shape.Now?.WithTheirRow(Load(file), window.Shape.HasBeenZen).Save(file);

        // The second row would stand exactly on the first.
        return place is { InZen: true } && isTheOnlyOne;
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

    /// <summary>A window that was never a row has nothing to say about where the row belongs; another one may have.</summary>
    internal WindowPlacement WithTheirRow(WindowPlacement? file, bool hasBeenZen) =>
        hasBeenZen || file?.Zen is null ? this : this with { Zen = file.Zen };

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

    /// <summary>What the other windows of mumblr look like from outside: a row is as high as nothing else it has.</summary>
    private static List<PixelRect> OtherRows()
    {
        var rows = new List<PixelRect>();
        if (!OperatingSystem.IsWindows())
            return rows;

        using var self = Process.GetCurrentProcess();
        foreach (var process in Process.GetProcessesByName(self.ProcessName))
        {
            using (process)
            {
                if (process.Id != self.Id && process.MainWindowHandle is var window && window != IntPtr.Zero
                    && GetWindowRect(window, out var rect) && rect.Bottom - rect.Top <= WindowShape.ZenSize.Height * HighestScaling)
                    rows.Add(new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top));
            }
        }

        return rows;
    }

    /// <summary>The whole window is 420 high at least, whatever the scaling.</summary>
    private const int HighestScaling = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    private static bool OthersAreRunning()
    {
        using var self = Process.GetCurrentProcess();
        var all = Process.GetProcessesByName(self.ProcessName);

        foreach (var process in all)
            process.Dispose();

        return all.Length > 1;
    }
}
