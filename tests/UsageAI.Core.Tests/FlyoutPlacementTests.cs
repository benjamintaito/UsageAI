using System.Drawing;
using UsageAI.Presentation;

namespace UsageAI.Tests;

public sealed class FlyoutPlacementTests
{
    private const int Gap = 8;
    private static readonly Size Popup = new(340, 400);

    // A primary monitor, a monitor to the upper left with negative
    // coordinates, and a small work area offset by taskbars on two sides.
    public static TheoryData<int, int, int, int> WorkAreas => new()
    {
        { 0, 0, 1920, 1032 },
        { -1280, -300, 1280, 984 },
        { 40, 48, 720, 500 },
    };

    [Theory]
    [MemberData(nameof(WorkAreas))]
    public void Popup_stays_inside_the_work_area_from_any_corner(int x, int y, int width, int height)
    {
        var work = new Rectangle(x, y, width, height);
        var anchors = new[]
        {
            new Point(work.Left, work.Top), new Point(work.Right, work.Top),
            new Point(work.Left, work.Bottom), new Point(work.Right, work.Bottom),
            new Point(work.Right - 60, work.Bottom - 120),
            // Clicks on a taskbar lie outside the work area.
            new Point(work.Left - 30, work.Bottom - 20), new Point(work.Right + 30, work.Top + 20),
            new Point(work.Right - 30, work.Bottom + 20), new Point(work.Right - 30, work.Top - 20),
        };

        foreach (var anchor in anchors)
        {
            var at = FlyoutPlacement.Calculate(anchor, Popup, work, Gap);
            Assert.True(work.Contains(new Rectangle(at, Popup)), $"Popup at {at} leaves {work} for anchor {anchor}");
        }
    }

    [Fact]
    public void Bottom_taskbar_opens_above_the_click_and_centred_on_it()
    {
        var work = new Rectangle(0, 0, 1920, 1032);

        var at = FlyoutPlacement.Calculate(new Point(1000, 1060), Popup, work, Gap);

        Assert.Equal(new Point(1000 - Popup.Width / 2, work.Bottom - Gap - Popup.Height), at);
    }

    [Fact]
    public void Top_taskbar_opens_below_the_click()
    {
        var work = new Rectangle(0, 48, 1920, 1032);
        var anchor = new Point(1800, 20);

        var at = FlyoutPlacement.Calculate(anchor, Popup, work, Gap);

        Assert.True(at.Y >= anchor.Y + Gap);
        Assert.Equal(work.Top + Gap, at.Y);
    }

    [Fact]
    public void Side_taskbars_keep_the_popup_next_to_the_edge()
    {
        var leftTaskbar = new Rectangle(60, 0, 1860, 1080);
        var rightTaskbar = new Rectangle(0, 0, 1860, 1080);

        var nearLeft = FlyoutPlacement.Calculate(new Point(30, 1000), Popup, leftTaskbar, Gap);
        var nearRight = FlyoutPlacement.Calculate(new Point(1890, 1000), Popup, rightTaskbar, Gap);

        Assert.Equal(leftTaskbar.Left + Gap, nearLeft.X);
        Assert.Equal(rightTaskbar.Right - Gap - Popup.Width, nearRight.X);
    }

    [Fact]
    public void Popup_larger_than_the_work_area_is_pinned_to_its_top_left()
    {
        var work = new Rectangle(100, 100, 200, 150);

        var at = FlyoutPlacement.Calculate(new Point(200, 300), Popup, work, Gap);

        Assert.Equal(new Point(work.Left + Gap, work.Top + Gap), at);
    }
}
