using UsageAI.Providers;

namespace UsageAI.Presentation;

/// <summary>
/// Every piece of text the tray icon and the panel show, built from snapshots
/// and an explicit "now" so it can be checked without a window or a clock.
/// Reset times are shown as a remaining duration, which reads the same in
/// any time zone.
/// </summary>
public static class UsageText
{
    public const string Waiting = "Waiting for the first reading…";
    public const string TooltipWaiting = "UsageAI — waiting for the first reading…";

    // NotifyIcon rejects tooltips longer than 127 characters.
    private const int MaxTooltipLength = 120;

    /// <summary>The window a provider is summarised by: its headline, or else its first.</summary>
    public static LimitWindow? Headline(ProviderSnapshot snapshot) =>
        snapshot.Windows.FirstOrDefault(w => w.Id == snapshot.HeadlineId) ?? snapshot.Windows.FirstOrDefault();

    /// <summary>"Weekly limit: 42% used · resets in 3d".</summary>
    public static string WindowLine(LimitWindow window, DateTimeOffset now)
    {
        var value = window.UsedFraction is { } fraction && double.IsFinite(fraction)
            ? $"{Percent(fraction)}% used"
            : window.UsedCount is { } count ? $"{count} today" : "No percentage available";
        var reset = window.ResetsAt is { } at ? $" · resets {RelativeTime(at, now)}" : "";
        return $"{window.Label}: {value}{reset}";
    }

    /// <summary>The single line shown for a provider that has no windows to list.</summary>
    public static string StatusLine(ProviderSnapshot snapshot, DateTimeOffset now)
    {
        if (snapshot.Status == ProviderStatus.RateLimited && snapshot.NextAttemptAt is { } next)
        {
            var minutes = Math.Max(1, Math.Ceiling((next - now).TotalMinutes));
            return "Usage check temporarily rate-limited (429).\n" +
                   "This does not mean your quota is exhausted.\n" +
                   $"Next attempt in {minutes:0} min.";
        }
        if (snapshot.Status == ProviderStatus.Ok)
        {
            return Headline(snapshot) is { } headline ? WindowLine(headline, now) : "No usage windows reported";
        }
        return snapshot.Message ?? "No data";
    }

    /// <summary>"in 42m", "in 3h", "in 2d"; "soon" once the moment has passed.</summary>
    public static string RelativeTime(DateTimeOffset at, DateTimeOffset now)
    {
        var delta = at - now;
        if (delta <= TimeSpan.Zero) return "soon";
        if (delta.TotalMinutes < 1) return "in less than 1m";
        if (delta.TotalHours < 1) return $"in {(int)delta.TotalMinutes}m";
        if (delta.TotalDays < 1) return $"in {(int)delta.TotalHours}h";
        return $"in {(int)delta.TotalDays}d";
    }

    /// <summary>The tray tooltip: one short entry per provider, cut to what the shell accepts.</summary>
    public static string Tooltip(IReadOnlyList<ProviderSnapshot> snapshots)
    {
        if (snapshots.Count == 0) return TooltipWaiting;

        var text = string.Join(" · ", snapshots.Select(TooltipEntry));
        return text.Length > MaxTooltipLength ? text[..(MaxTooltipLength - 3)] + "..." : text;
    }

    private static string TooltipEntry(ProviderSnapshot snapshot)
    {
        var headline = Headline(snapshot);
        return snapshot.Status switch
        {
            ProviderStatus.Ok when headline?.UsedFraction is { } fraction && double.IsFinite(fraction) =>
                $"{snapshot.DisplayName} {Percent(fraction)}%",
            ProviderStatus.Ok when headline?.UsedCount is { } count =>
                $"{snapshot.DisplayName} {count}",
            ProviderStatus.Ok or ProviderStatus.NothingMetered => $"{snapshot.DisplayName}: no data",
            ProviderStatus.NeedsAuth => $"{snapshot.DisplayName}: sign in",
            ProviderStatus.CredentialExpired => $"{snapshot.DisplayName}: pending",
            ProviderStatus.RateLimited => $"{snapshot.DisplayName}: rate limited",
            _ => $"{snapshot.DisplayName}: error",
        };
    }

    /// <summary>
    /// The highest used fraction across every healthy provider, clamped to
    /// 0–1, or <c>null</c> when no provider has a percentage to show.
    /// </summary>
    public static double? HighestFraction(IReadOnlyList<ProviderSnapshot> snapshots)
    {
        double? highest = null;
        foreach (var snapshot in snapshots)
        {
            if (snapshot.Status != ProviderStatus.Ok) continue;
            foreach (var window in snapshot.Windows)
            {
                if (window.UsedFraction is { } fraction && double.IsFinite(fraction) &&
                    (highest is null || fraction > highest))
                {
                    highest = fraction;
                }
            }
        }
        return highest is { } value ? Math.Clamp(value, 0, 1) : null;
    }

    /// <summary>
    /// Panel order: Codex, additional Claude Code profiles, the main Claude
    /// Code profile, Antigravity, then anything else; ties by display name.
    /// </summary>
    public static IReadOnlyList<ProviderSnapshot> InDisplayOrder(IEnumerable<ProviderSnapshot> snapshots) =>
        snapshots
            .OrderBy(Rank)
            .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static int Rank(ProviderSnapshot snapshot) => snapshot.Id switch
    {
        "codex" => 0,
        var id when id.StartsWith("claude-", StringComparison.Ordinal) => 1,
        "claude" => 2,
        "gemini" => 3,
        _ => 100,
    };

    private static string Percent(double fraction) => $"{Math.Clamp(fraction, 0, 1) * 100:0}";
}
