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
        var (fraction, hasReading) = HighestFraction(snapshots);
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

    public static string TooltipFor(IReadOnlyList<ProviderSnapshot> snapshots)
    {
        if (snapshots.Count == 0) return "UsageAI — esperando la primera lectura…";

        var lines = snapshots.Select(DescribeLine);
        // NotifyIcon truncates tooltips beyond 127 characters on older
        // Windows shells; keep it tight and let the flyout carry detail.
        var text = string.Join(" · ", lines);
        return text.Length > 120 ? text[..117] + "..." : text;
    }

    private static string DescribeLine(ProviderSnapshot snapshot)
    {
        var headline = snapshot.Windows.FirstOrDefault(w => w.Id == snapshot.HeadlineId) ?? snapshot.Windows.FirstOrDefault();
        return snapshot.Status switch
        {
            ProviderStatus.Ok when headline?.UsedFraction is { } fraction =>
                $"{snapshot.DisplayName} {fraction * 100:0}%",
            ProviderStatus.Ok when headline?.UsedCount is { } count =>
                $"{snapshot.DisplayName} {count}",
            ProviderStatus.NeedsAuth => $"{snapshot.DisplayName}: iniciar sesión",
            ProviderStatus.CredentialExpired => $"{snapshot.DisplayName}: pendiente",
            ProviderStatus.RateLimited => $"{snapshot.DisplayName}: consulta en espera",
            ProviderStatus.NothingMetered => $"{snapshot.DisplayName}: sin datos",
            _ => $"{snapshot.DisplayName}: error",
        };
    }

    private static (double fraction, bool hasReading) HighestFraction(IReadOnlyList<ProviderSnapshot> snapshots)
    {
        double? highest = null;
        foreach (var snapshot in snapshots)
        {
            if (snapshot.Status != ProviderStatus.Ok) continue;
            foreach (var window in snapshot.Windows)
            {
                if (window.UsedFraction is { } fraction && (highest is null || fraction > highest))
                {
                    highest = fraction;
                }
            }
        }
        return highest is { } value ? (Math.Clamp(value, 0, 1), true) : (0, false);
    }

    internal static Color BandColor(double fraction) => fraction switch
    {
        < 0.7 => Color.FromArgb(255, 88, 199, 122),
        < 0.9 => Color.FromArgb(255, 240, 180, 60),
        _ => Color.FromArgb(255, 229, 83, 74),
    };
}
