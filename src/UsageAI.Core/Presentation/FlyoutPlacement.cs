using System.Drawing;

namespace UsageAI.Presentation;

public static class FlyoutPlacement
{
    /// <summary>
    /// Where to put a popup of <paramref name="size"/> opened from
    /// <paramref name="anchor"/> (the click on the tray icon). It prefers to
    /// sit above the anchor, flips below it when the taskbar is at the top,
    /// and is then clamped into <paramref name="workArea"/>, which also
    /// covers taskbars docked left or right and monitors with negative
    /// coordinates.
    /// </summary>
    public static Point Calculate(Point anchor, Size size, Rectangle workArea, int gap)
    {
        var left = workArea.Left + gap;
        var top = workArea.Top + gap;
        var right = Math.Max(left, workArea.Right - gap - size.Width);
        var bottom = Math.Max(top, workArea.Bottom - gap - size.Height);
        var y = anchor.Y - size.Height - gap;
        if (y < top) y = anchor.Y + gap;
        return new Point(Math.Clamp(anchor.X - size.Width / 2, left, right), Math.Clamp(y, top, bottom));
    }
}
