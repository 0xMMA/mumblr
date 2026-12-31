using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Mumblr.App.Config;

namespace Mumblr.App.Views;

/// <summary>
/// The two shapes the window has: the full one, and the row of Zen mode without a frame. One window and not two,
/// because everything that happens to it - the focus, the taskbar, the way to herdr - goes on across the change.
/// </summary>
internal sealed class WindowShape
{
    /// <summary>What the row needs, and no more; <c>ZenRow</c> in the markup is laid out for it.</summary>
    internal static readonly Size ZenSize = new(320, 54);

    /// <summary>To the edges of the screen, until somebody drags it elsewhere.</summary>
    private const int Margin = 16;

    private readonly Window window;
    private readonly Size smallest;

    public WindowShape(Window window)
    {
        this.window = window;
        smallest = new(window.MinWidth, window.MinHeight);

        // Followed while it is open and not asked for at the end: a maximized window no longer knows
        // where it would go back to. Posted, because the move that maximizing makes is reported before
        // the state that explains it.
        window.Opened += (_, _) => Dispatcher.UIThread.Post(Follow, DispatcherPriority.Background);
        window.PositionChanged += (_, _) => Dispatcher.UIThread.Post(Follow, DispatcherPriority.Background);
        window.Resized += (_, _) => Dispatcher.UIThread.Post(Follow, DispatcherPriority.Background);
    }

    public bool IsZen { get; private set; }

    /// <summary>Where the full window is, or was before it became a row.</summary>
    public WindowPlacement? Full { get; set; }

    public ScreenPoint? Zen { get; set; }

    /// <summary>This window has stood as a row, so <see cref="Zen"/> is its own word and not what the file said.</summary>
    public bool HasBeenZen { get; private set; }

    /// <summary>Where the rows of other mumblr windows are. They look alike, and one on top of another is one.</summary>
    internal Func<IReadOnlyList<PixelRect>> OtherRows { get; set; } = () => [];

    /// <summary>All of it, to be written down.</summary>
    public WindowPlacement? Now => Full is null ? null : Full with
    {
        Maximized = IsZen ? Full.Maximized : window.WindowState == WindowState.Maximized,
        Zen = Zen,
        InZen = IsZen,
    };

    private ScreenPoint? steppedAside;

    private void Follow()
    {
        if (window is not { IsVisible: true, WindowState: WindowState.Normal })
            return;

        if (!IsZen)
            Full = Here();
        // Where it had to go because of another row is not where somebody wants it.
        else if (new ScreenPoint(window.Position.X, window.Position.Y) is var here && here != steppedAside)
            (Zen, steppedAside) = (here, null);
    }

    private WindowPlacement Here() => new(window.Position.X, window.Position.Y, window.Width, window.Height);

    public void Become(bool zen)
    {
        if (IsZen == zen)
            return;

        if (zen)
            Shrink();
        else
            Grow();
    }

    private void Shrink()
    {
        // Before the first show there is nothing to follow yet.
        Full = (Full ?? Here()) with { Maximized = window.WindowState == WindowState.Maximized };
        var screens = Screens();
        var here = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        IsZen = HasBeenZen = true;

        window.WindowState = WindowState.Normal;
        window.WindowDecorations = WindowDecorations.None;
        window.CanResize = window.CanMaximize = false;
        window.MinWidth = window.MinHeight = 0;
        window.Width = ZenSize.Width;
        window.Height = ZenSize.Height;
        window.WindowStartupLocation = WindowStartupLocation.Manual;

        var corner = here is null ? (ScreenPoint?)null : CornerOf(here.WorkingArea, here.Scaling);
        if (((Zen is { } last ? Reachable(last, screens) : null) ?? corner) is { } place)
        {
            var free = BesideOthers(place, screens, OtherRows());
            steppedAside = free == place ? null : free;
            window.Position = new(free.X, free.Y);
        }
    }

    private void Grow()
    {
        IsZen = false;

        window.WindowDecorations = WindowDecorations.Full;
        window.CanResize = window.CanMaximize = true;
        window.MinWidth = smallest.Width;
        window.MinHeight = smallest.Height;

        // Never null: becoming a row is what sets it.
        (Full! with { Maximized = false }).ApplyTo(window, sizeOnly: false);

        // Its monitor is gone, and out of a corner it would grow over the edge.
        if (!Full.IsReachable(window.Screens.All.Select(screen => screen.WorkingArea)) && window.Screens.ScreenFromWindow(window) is { } screen)
            window.Position = screen.WorkingArea.Position;

        if (!Full.Maximized)
            return;

        // A size reaches Windows with the next layout. Maximized before that, the window would have the row to
        // go back to.
        window.UpdateLayout();
        window.WindowState = WindowState.Maximized;
    }

    private List<(PixelRect Area, double Scaling)> Screens() =>
        window.Screens.All.Select(screen => (screen.Bounds, screen.Scaling)).ToList();

    /// <summary>Bottom right, where nothing in a terminal is.</summary>
    internal static ScreenPoint CornerOf(PixelRect area, double scaling)
    {
        var size = PixelSize.FromSize(ZenSize, scaling);
        var margin = (int)(Margin * scaling);
        return new(area.Right - size.Width - margin, area.Bottom - size.Height - margin);
    }

    /// <summary>The same place, or as far above it as it takes to cover no other row.</summary>
    internal static ScreenPoint BesideOthers(ScreenPoint place, IReadOnlyList<(PixelRect Area, double Scaling)> screens, IReadOnlyList<PixelRect> others)
    {
        var (area, scaling) = screens.FirstOrDefault(screen => screen.Area.Contains(new PixelPoint(place.X, place.Y)));
        if (scaling <= 0)
            return place;

        var row = new PixelRect(new PixelPoint(place.X, place.Y), PixelSize.FromSize(ZenSize, scaling));
        var gap = (int)(8 * scaling);
        while (others.Where(other => other.Intersects(row)).ToList() is { Count: > 0 } below)
            row = row.WithY(below.Min(other => other.Y) - row.Height - gap);

        // Nothing free up to the top. Then it is as it would have been.
        return row.Y < area.Y ? place : new(row.X, row.Y);
    }

    /// <summary>
    /// The same place, moved in where a part of the row would be over the edge: there is no title bar to pull it
    /// back by. Null when its monitor is gone. On top of the taskbar is a place like any other.
    /// </summary>
    internal static ScreenPoint? Reachable(ScreenPoint place, IReadOnlyList<(PixelRect Area, double Scaling)> screens)
    {
        foreach (var (area, scaling) in screens)
        {
            var size = PixelSize.FromSize(ZenSize, scaling);
            if (!area.Contains(new PixelPoint(place.X + size.Width / 2, place.Y + size.Height / 2)))
                continue;

            return new(
                Math.Clamp(place.X, area.X, Math.Max(area.X, area.Right - size.Width)),
                Math.Clamp(place.Y, area.Y, Math.Max(area.Y, area.Bottom - size.Height)));
        }

        return null;
    }
}
