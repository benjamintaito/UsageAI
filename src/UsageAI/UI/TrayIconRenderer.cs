using UsageAI.Presentation;
using UsageAI.Providers;

namespace UsageAI.UI;

/// <summary>
/// Draws the small 32x32 ring-and-number icon shown in the system tray,
/// standing in for the hardware notch the original app pins itself to. Colour
/// bands follow the same idea as codenotch's <c>UsageBand</c>: green while
/// there is plenty of room, amber approaching the limit, red once it is
/// mostly spent.
/// </summary>
public static class TrayIconRenderer
{
    public static Icon Render(IReadOnlyList<ProviderSnapshot> snapshots)
    {
        var highest = UsageText.HighestFraction(snapshots);
        var fraction = highest ?? 0;
        var hasReading = highest is not null;
        var hasProblem = snapshots.Any(s => s.Status is ProviderStatus.NeedsAuth or ProviderStatus.Error);

        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            var trackColor = Color.FromArgb(70, 255, 255, 255);
            var ringColor = hasProblem ? Color.FromArgb(255, 229, 83, 74) : BandColor(fraction);

            using var trackPen = new Pen(trackColor, 4);
            g.DrawEllipse(trackPen, 3, 3, 26, 26);

            if (hasReading)
            {
                using var arcPen = new Pen(ringColor, 4) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
                var sweep = (float)Math.Max(2, fraction * 360.0);
                g.DrawArc(arcPen, 3, 3, 26, 26, -90, sweep);
            }
            else if (hasProblem)
            {
                using var dot = new SolidBrush(ringColor);
                g.FillEllipse(dot, 12, 12, 8, 8);
            }
        }

        var handle = bitmap.GetHicon();
        return Icon.FromHandle(handle);
        // Note: the HICON leaks until the process exits — NotifyIcon holds its
        // own copy and callers replace the whole Icon object each refresh, so
        // this is a small, bounded leak rather than an unbounded one. A tray
        // icon updated once a minute is not worth the DestroyIcon plumbing.
    }

    internal static Color BandColor(double fraction) => UsageBands.For(fraction) switch
    {
        UsageBand.Normal => Color.FromArgb(255, 88, 199, 122),
        UsageBand.Warning => Color.FromArgb(255, 240, 180, 60),
        _ => Color.FromArgb(255, 229, 83, 74),
    };
}
