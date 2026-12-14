using UsageAI.Presentation;
using UsageAI.Providers;

namespace UsageAI.Tests;

public sealed class UsageTextTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    private static ProviderSnapshot Ok(string id, string name, params LimitWindow[] windows) =>
        new(id, name, ProviderStatus.Ok, windows, HeadlineId: windows.FirstOrDefault()?.Id);

    [Theory]
    [InlineData(-5, "soon")]
    [InlineData(0, "soon")]
    [InlineData(0.5, "in less than 1m")]
    [InlineData(1, "in 1m")]
    [InlineData(59.9, "in 59m")]
    [InlineData(60, "in 1h")]
    [InlineData(23 * 60 + 59, "in 23h")]
    [InlineData(24 * 60, "in 1d")]
    [InlineData(6.5 * 24 * 60, "in 6d")]
    public void Relative_time_reads_as_a_remaining_duration(double minutesAhead, string expected) =>
        Assert.Equal(expected, UsageText.RelativeTime(Now.AddMinutes(minutesAhead), Now));

    [Fact]
    public void Relative_time_does_not_depend_on_the_offset_a_time_is_written_in()
    {
        var utc = Now.AddHours(3);
        var santiago = utc.ToOffset(TimeSpan.FromHours(-3));

        Assert.Equal(UsageText.RelativeTime(utc, Now), UsageText.RelativeTime(santiago, Now));
    }

    [Theory]
    [InlineData(0.0, "0%")]
    [InlineData(0.124, "12%")]
    [InlineData(0.999, "100%")]
    [InlineData(1.7, "100%")]
    [InlineData(-0.2, "0%")]
    public void Window_line_shows_a_clamped_whole_percentage(double fraction, string expected)
    {
        var line = UsageText.WindowLine(new LimitWindow("session", "Current session", fraction, Now.AddMinutes(42)), Now);

        Assert.Equal($"Current session: {expected} used · resets in 42m", line);
    }

    [Fact]
    public void Window_line_without_a_percentage_does_not_invent_one()
    {
        Assert.Equal("Requests: 7 today",
            UsageText.WindowLine(new LimitWindow("requests", "Requests", null, null, 7), Now));
        Assert.Equal("Mystery: No percentage available",
            UsageText.WindowLine(new LimitWindow("x", "Mystery", null, null), Now));
        Assert.Equal("Broken: No percentage available",
            UsageText.WindowLine(new LimitWindow("x", "Broken", double.NaN, null), Now));
    }

    [Fact]
    public void Rate_limited_status_says_when_the_next_attempt_is()
    {
        var snapshot = ProviderSnapshot.Limited("claude", "Claude Code", TimeSpan.FromMinutes(5)) with
        {
            NextAttemptAt = Now.AddSeconds(4 * 60 + 1),
        };

        var text = UsageText.StatusLine(snapshot, Now);

        Assert.Contains("429", text);
        Assert.Contains("does not mean your quota is exhausted", text);
        Assert.EndsWith("Next attempt in 5 min.", text);
    }

    [Fact]
    public void Rate_limited_status_never_shows_less_than_a_minute()
    {
        var snapshot = ProviderSnapshot.Limited("claude", "Claude Code", TimeSpan.Zero) with
        {
            NextAttemptAt = Now.AddMinutes(-3),
        };

        Assert.EndsWith("Next attempt in 1 min.", UsageText.StatusLine(snapshot, Now));
    }

    [Fact]
    public void Other_statuses_show_their_message()
    {
        Assert.Equal("Sign in", UsageText.StatusLine(ProviderSnapshot.NeedsAuth("a", "A", "Sign in"), Now));
        Assert.Equal("No data", UsageText.StatusLine(
            new ProviderSnapshot("a", "A", ProviderStatus.Error, Array.Empty<LimitWindow>()), Now));
    }

    [Fact]
    public void Tooltip_summarises_each_provider_by_its_headline()
    {
        var snapshots = new[]
        {
            Ok("codex", "Codex", new LimitWindow("primary", "5h limit", 0.31, null)),
            Ok("count", "Counter", new LimitWindow("requests", "Requests", null, null, 7)),
            ProviderSnapshot.NeedsAuth("claude", "Claude Code", "Sign in"),
            ProviderSnapshot.Expired("claude-a", "Claude Code (a)", "expired"),
            ProviderSnapshot.Limited("claude-b", "B", TimeSpan.Zero),
            ProviderSnapshot.Failed("claude-c", "C", "boom"),
        };

        Assert.Equal("Codex 31% · Counter 7 · Claude Code: sign in · Claude Code (a): pending · B: rate limited · C: error",
            UsageText.Tooltip(snapshots));
    }

    [Fact]
    public void Tooltip_fits_what_the_shell_accepts()
    {
        var many = Enumerable.Range(0, 12)
            .Select(i => Ok($"p{i}", $"Claude Code (profile number {i})", new LimitWindow("session", "Session", 0.5, null)))
            .ToArray();

        var tooltip = UsageText.Tooltip(many);

        Assert.True(tooltip.Length <= 127, $"Tooltip is {tooltip.Length} characters long");
        Assert.EndsWith("...", tooltip);
    }

    [Fact]
    public void Tooltip_before_the_first_reading_says_so() =>
        Assert.Equal(UsageText.TooltipWaiting, UsageText.Tooltip(Array.Empty<ProviderSnapshot>()));

    [Fact]
    public void Highest_fraction_ignores_unhealthy_providers_and_is_clamped()
    {
        var snapshots = new[]
        {
            Ok("codex", "Codex", new LimitWindow("a", "A", 0.2, null), new LimitWindow("b", "B", 0.8, null)),
            Ok("claude", "Claude", new LimitWindow("a", "A", double.NaN, null), new LimitWindow("c", "C", null, null, 3)),
            new ProviderSnapshot("x", "X", ProviderStatus.Error, new[] { new LimitWindow("a", "A", 0.99, null) }),
        };

        Assert.Equal(0.8, UsageText.HighestFraction(snapshots));
        Assert.Equal(1.0, UsageText.HighestFraction(new[] { Ok("o", "O", new LimitWindow("a", "A", 1.4, null)) }));
        Assert.Null(UsageText.HighestFraction(Array.Empty<ProviderSnapshot>()));
        Assert.Null(UsageText.HighestFraction(new[] { ProviderSnapshot.NeedsAuth("a", "A", "m") }));
    }

    [Fact]
    public void Panel_order_is_codex_extra_profiles_main_profile_then_the_rest()
    {
        var ordered = UsageText.InDisplayOrder(new[]
        {
            Ok("gemini", "Antigravity"),
            Ok("claude", "Claude Code (organization)"),
            Ok("other", "Other"),
            Ok("codex", "Codex"),
            Ok("claude-2", "Claude Code (work)"),
            Ok("claude-1", "Claude Code (personal)"),
        });

        Assert.Equal(new[]
        {
            "Codex", "Claude Code (personal)", "Claude Code (work)", "Claude Code (organization)", "Antigravity", "Other",
        }, ordered.Select(s => s.DisplayName));
    }

    [Theory]
    [InlineData(0.0, UsageBand.Normal)]
    [InlineData(0.699, UsageBand.Normal)]
    [InlineData(0.7, UsageBand.Warning)]
    [InlineData(0.899, UsageBand.Warning)]
    [InlineData(0.9, UsageBand.Critical)]
    [InlineData(1.0, UsageBand.Critical)]
    public void Bands_change_at_70_and_90_percent(double fraction, UsageBand expected) =>
        Assert.Equal(expected, UsageBands.For(fraction));

    [Fact]
    public void Headline_falls_back_to_the_first_window()
    {
        var first = new LimitWindow("a", "A", 0.1, null);
        var second = new LimitWindow("b", "B", 0.2, null);
        var snapshot = new ProviderSnapshot("p", "P", ProviderStatus.Ok, new[] { first, second }, HeadlineId: "b");

        Assert.Same(second, UsageText.Headline(snapshot));
        Assert.Same(first, UsageText.Headline(snapshot with { HeadlineId = "missing" }));
        Assert.Null(UsageText.Headline(ProviderSnapshot.NeedsAuth("p", "P", "m")));
    }
}
