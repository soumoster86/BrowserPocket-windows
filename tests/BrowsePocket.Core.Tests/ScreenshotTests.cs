using BrowsePocket.Browser;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class ScreenshotTests
{
    [Fact]
    public void The_file_name_is_safe_and_dated()
    {
        var name = Screenshot.FileName("News: <today>?", new DateTime(2026, 11, 27, 14, 5, 9));
        Assert.Equal("Screenshot of News today 2026-11-27 14.05.09.png", name);
        Assert.True(Screenshot.FileName(new string('a', 400), DateTime.UnixEpoch).Length < 110);
    }

    [Fact]
    public void A_whole_page_is_cut_at_the_engines_limit()
    {
        Assert.Equal((1200d, 3000d, false), Screenshot.FullPageSize(1199.2, 3000, 1.5));
        var (width, height, cut) = Screenshot.FullPageSize(1200, 90_000, 2);
        Assert.Equal((1200d, 8192d, true), (width, height, cut));
        Assert.Equal((1d, 1d, false), Screenshot.FullPageSize(0, 0, 1));
    }

    [Fact]
    public void A_picture_is_never_drawn_larger_than_life_and_a_whole_page_keeps_its_width()
    {
        // 1500 pixels at 150% scale is 1000 across at life size.
        Assert.Equal((1000d, 500d), Screenshot.FitToSpace(2000, 2000, 1500, 750, 1.5, wholePage: false));
        // Too tall for the space: the visible picture shrinks to fit, a whole page scrolls.
        Assert.Equal((200d, 400d), Screenshot.FitToSpace(1000, 400, 1000, 2000, 1, wholePage: false));
        Assert.Equal((1000d, 2000d), Screenshot.FitToSpace(1000, 400, 1000, 2000, 1, wholePage: true));
        Assert.Equal((0d, 0d), Screenshot.FitToSpace(0, 400, 1000, 2000, 1, wholePage: true));
    }

    [Fact]
    public void A_drag_in_any_direction_selects_the_pixels_under_it()
    {
        var expected = new PixelRect(200, 100, 600, 300);
        Assert.Equal(expected, Screenshot.Selection(500, 250, 1000, 500, 100, 50, 400, 200));
        Assert.Equal(expected, Screenshot.Selection(500, 250, 1000, 500, 400, 200, 100, 50));
    }

    [Fact]
    public void A_drag_past_the_edge_stops_at_the_edge_and_a_click_selects_nothing()
    {
        Assert.Equal(new PixelRect(0, 0, 100, 100), Screenshot.Selection(100, 100, 100, 100, -50, -50, 500, 500));
        Assert.Null(Screenshot.Selection(100, 100, 100, 100, 10, 10, 11, 40));
        Assert.Null(Screenshot.Selection(0, 0, 100, 100, 0, 0, 50, 50));
    }
}
