namespace UsageAI.UI;

public static class FlyoutPlacement
{
    /// <summary>Prefer above the clicked icon; flip below at the top edge, then clamp to the monitor.</summary>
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
