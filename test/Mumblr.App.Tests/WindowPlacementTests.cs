using Avalonia;
using Mumblr.App.Config;

namespace Mumblr.App.Tests;

public sealed class WindowPlacementTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("mumblr-window-").FullName;

    private string FileName => Path.Combine(directory, "window.json");

    private static readonly PixelRect Left = new(-1920, 0, 1920, 1040);
    private static readonly PixelRect Main = new(0, 0, 2560, 1400);

    [Fact]
    public void Comes_back_the_way_it_was_saved()
    {
        var placement = new WindowPlacement(-480, 0, 480, 1000);

        placement.Save(FileName);

        WindowPlacement.Load(FileName).ShouldBe(placement);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{"X":0,"Y":0,"Width":-5,"Height":100}""")]
    public void Anything_else_is_as_good_as_no_file(string content)
    {
        File.WriteAllText(FileName, content);

        WindowPlacement.Load(FileName).ShouldBeNull();
        WindowPlacement.Load(Path.Combine(directory, "missing.json")).ShouldBeNull();
    }

    [Fact]
    public void A_window_on_a_monitor_that_is_gone_does_not_go_there()
    {
        var onTheLeft = new WindowPlacement(-500, 0, 480, 1000);

        onTheLeft.IsReachable([Main, Left]).ShouldBeTrue();
        onTheLeft.IsReachable([Main]).ShouldBeFalse();
    }

    [Fact]
    public void A_corner_with_too_little_title_bar_to_grab_does_not_count()
    {
        new WindowPlacement(2540, 10, 480, 800).IsReachable([Main]).ShouldBeFalse();
        new WindowPlacement(2400, 10, 480, 800).IsReachable([Main]).ShouldBeTrue();
        new WindowPlacement(100, -200, 480, 800).IsReachable([Main]).ShouldBeFalse();
    }

    [Fact]
    public void A_window_higher_than_the_screen_is_cut_to_it_and_starts_at_its_top()
    {
        var laptop = new PixelRect(0, 0, 1920, 1140);

        var fitted = new WindowPlacement(1400, 60, 480, 1980).FittedTo(laptop, scaling: 1.5);

        // 1140 pixels are 760 units at that scaling, and the title bar needs some of them.
        fitted.Height.ShouldBeLessThan(760);
        fitted.Y.ShouldBe(0);
        fitted.X.ShouldBe(1400);
    }

    [Fact]
    public void A_window_that_fits_stays_as_it_is()
    {
        var placement = new WindowPlacement(1400, 60, 480, 800);

        placement.FittedTo(Main, scaling: 1).ShouldBe(placement);
    }

    public void Dispose() => TestDirectories.Delete(directory);
}
