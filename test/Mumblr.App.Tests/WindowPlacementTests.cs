using Avalonia;
using Mumblr.App.Config;
using Mumblr.App.Views;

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

    [Fact]
    public void The_row_has_a_place_of_its_own()
    {
        var placement = new WindowPlacement(100, 50, 480, 800, Zen: new(2200, 1300), InZen: true);

        placement.Save(FileName);

        WindowPlacement.Load(FileName).ShouldBe(placement);
    }

    [Fact]
    public void A_file_from_before_Zen_mode_opens_the_whole_window()
    {
        File.WriteAllText(FileName, """{"X":10,"Y":20,"Width":480,"Height":800,"Maximized":false}""");

        WindowPlacement.Load(FileName).ShouldBe(new WindowPlacement(10, 20, 480, 800));
    }

    [Theory]
    [InlineData(1, 2224, 1330)]
    [InlineData(1.5, 2056, 1295)]
    public void The_row_starts_bottom_right_whatever_the_scaling(double scaling, int x, int y) =>
        WindowShape.CornerOf(Main, scaling).ShouldBe(new ScreenPoint(x, y));

    [Theory]
    [InlineData(700, 400, 700, 400)]
    [InlineData(2300, 1370, 2240, 1346)] // dragged half over the edge
    [InlineData(-1980, 10, -1920, 10)] // on the other monitor, and over its left side
    public void The_row_goes_back_to_where_it_was_dragged_and_all_of_it_is_there(int x, int y, int thenX, int thenY) =>
        WindowShape.Reachable(new(x, y), [(Main, 1), (Left, 1)]).ShouldBe(new ScreenPoint(thenX, thenY));

    [Fact]
    public void A_row_whose_monitor_is_gone_has_no_place_to_go_back_to() =>
        WindowShape.Reachable(new(-900, 400), [(Main, 1)]).ShouldBeNull();

    [Fact]
    public void A_row_stands_above_the_ones_that_are_there_already()
    {
        ScreenPoint place = new(2224, 1330);
        PixelRect Row(int y) => new(2224, y, 320, 54);

        WindowShape.BesideOthers(place, [(Main, 1)], []).ShouldBe(place);
        WindowShape.BesideOthers(place, [(Main, 1)], [Row(1330)]).ShouldBe(new ScreenPoint(2224, 1268));
        WindowShape.BesideOthers(place, [(Main, 1)], [Row(1260), Row(1330)]).ShouldBe(new ScreenPoint(2224, 1198));
        WindowShape.BesideOthers(place, [(Main, 1)], [new(0, 0, 320, 54)]).ShouldBe(place);
        WindowShape.BesideOthers(new(2224, 20), [(Main, 1)], [Row(20)]).ShouldBe(new ScreenPoint(2224, 20), "there is nothing above");
    }

    [Fact]
    public void A_window_that_was_never_a_row_leaves_its_place_to_the_others()
    {
        WindowPlacement mine = new(10, 20, 480, 800, Zen: new(1, 1)), file = new(0, 0, 480, 800, Zen: new(700, 400));

        mine.WithTheirRow(file, hasBeenZen: false).ShouldBe(mine with { Zen = new(700, 400) });
        mine.WithTheirRow(file, hasBeenZen: true).ShouldBe(mine);
        mine.WithTheirRow(null, hasBeenZen: false).ShouldBe(mine);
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
