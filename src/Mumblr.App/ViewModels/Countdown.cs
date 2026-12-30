using System;
using Avalonia.Threading;

namespace Mumblr.App.ViewModels;

/// <summary>Does something once, after a while, unless it is restarted or stopped first.</summary>
internal sealed class Countdown
{
    private readonly DispatcherTimer timer;

    public Countdown(TimeSpan duration, Action elapsed)
    {
        timer = new DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            elapsed();
        };
    }

    public void Restart()
    {
        timer.Stop();
        timer.Start();
    }

    public void Stop() => timer.Stop();
}
