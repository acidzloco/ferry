using Avalonia;
using Ferry.App.Views;

namespace Ferry.App.Tests;

public class BannerPlacementTests
{
    [Fact]
    public void Bottom_right_at_100_percent() =>
        Assert.Equal(new PixelPoint(1920 - 360 - 16, 1040 - 64 - 16),
            BannerPlacement.BottomRight(new PixelRect(0, 0, 1920, 1040), 1.0, new Size(360, 64)));

    [Fact]
    public void Bottom_right_at_150_percent_on_4k() =>
        Assert.Equal(new PixelPoint(3840 - 540 - 24, 2112 - 96 - 24),
            BannerPlacement.BottomRight(new PixelRect(0, 0, 3840, 2112), 1.5, new Size(360, 64)));

    [Fact]
    public void Bottom_right_on_a_monitor_left_of_primary() =>
        Assert.Equal(new PixelPoint(-2560 + 2560 - 450 - 20, 1400 - 80 - 20),
            BannerPlacement.BottomRight(new PixelRect(-2560, 0, 2560, 1400), 1.25, new Size(360, 64)));

    [Fact]
    public void A_banner_wider_than_the_screen_still_starts_on_it() =>
        Assert.Equal(new PixelPoint(0, 0), BannerPlacement.BottomRight(new PixelRect(0, 0, 300, 50), 1.0, new Size(360, 64)));

    [Theory]
    [InlineData(500, 300, 500, 300)]        // fits: left where it is
    [InlineData(-900, -50, 0, 0)]           // off the top left
    [InlineData(5000, 5000, 1560, 976)]     // off the bottom right
    public void A_dragged_notice_stays_wholly_on_the_screen(int x, int y, int atX, int atY) =>
        Assert.Equal(new PixelPoint(atX, atY),
            BannerPlacement.Inside(new PixelRect(0, 0, 1920, 1040), new PixelPoint(x, y), new PixelSize(360, 64)));
}

public class SharingBannerWindowTests
{
    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void Banner_has_no_title_bar_so_placement_measures_what_shows()
    {
        // Position is the window's outer corner; with a title bar the client size would put the notice
        // that much lower, onto the taskbar.
        var banner = new SharingBannerWindow();
        Assert.Equal(Avalonia.Controls.WindowDecorations.None, banner.WindowDecorations);
    }
}
