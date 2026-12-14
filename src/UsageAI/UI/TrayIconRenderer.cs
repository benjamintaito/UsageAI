using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using UsageAI.Presentation;
using UsageAI.Providers;

namespace UsageAI.UI;

/// <summary>
/// A rendered tray icon together with the native handle behind it.
/// <see cref="Icon.FromHandle"/> does not take ownership of the handle, so
/// disposing the <see cref="Icon"/> alone would leak one icon handle per
/// refresh; this type destroys it.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private IntPtr _handle;

    internal TrayIcon(IntPtr handle)
    {
        _handle = handle;
        Icon = Icon.FromHandle(handle);
    }

    public Icon Icon { get; }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle == IntPtr.Zero) return;
        Icon.Dispose();
        DestroyIcon(handle);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}

/// <summary>
/// Draws the small 32x32 ring icon shown in the system tray: green while
/// there is plenty of room, amber approaching the limit, red once it is
/// mostly spent or a provider needs attention.
/// </summary>
public static class TrayIconRenderer
{
    private static readonly Color Problem = Color.FromArgb(255, 229, 83, 74);

    /// <summary>Renders the icon for these snapshots. The caller disposes the result.</summary>
    public static TrayIcon Render(IReadOnlyList<ProviderSnapshot> snapshots)
    {
        var highest = UsageText.HighestFraction(snapshots);
        var hasProblem = snapshots.Any(s => s.Status is ProviderStatus.NeedsAuth or ProviderStatus.Error);

        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var trackPen = new Pen(Color.FromArgb(70, 255, 255, 255), 4);
            g.DrawEllipse(trackPen, 3, 3, 26, 26);

            if (highest is { } fraction)
            {
                var ringColor = hasProblem ? Problem : BandColor(fraction);
                using var arcPen = new Pen(ringColor, 4) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                var sweep = (float)Math.Max(2, fraction * 360.0);
                g.DrawArc(arcPen, 3, 3, 26, 26, -90, sweep);
            }
            else if (hasProblem)
            {
                using var dot = new SolidBrush(Problem);
                g.FillEllipse(dot, 12, 12, 8, 8);
            }
        }

        return new TrayIcon(bitmap.GetHicon());
    }

    internal static Color BandColor(double fraction) => UsageBands.For(fraction) switch
    {
        UsageBand.Normal => Color.FromArgb(255, 88, 199, 122),
        UsageBand.Warning => Color.FromArgb(255, 240, 180, 60),
        _ => Problem,
    };
}
