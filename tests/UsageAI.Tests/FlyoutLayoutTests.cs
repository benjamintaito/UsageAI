using UsageAI.Providers;
using UsageAI.UI;

namespace UsageAI.Tests;

public sealed class FlyoutLayoutTests
{
    private static FlowLayoutPanel Rows(FlyoutForm form) => form.Controls.OfType<FlowLayoutPanel>().Single();

    [Fact]
    public void Flyout_is_created_without_a_window_handle() => Sta.Run(() =>
    {
        // A handle at startup would let the hidden panel take focus or show up in Alt+Tab.
        using var form = new FlyoutForm();

        Assert.False(form.IsHandleCreated);
    });

    [Fact]
    public void Panel_grows_and_shrinks_with_its_content() => Sta.Run(() =>
    {
        using var form = new FlyoutForm();

        form.Render(Array.Empty<ProviderSnapshot>());
        var waitingHeight = form.Height;
        form.Render(Samples.All());
        var fullHeight = form.Height;
        form.Render(new[] { Samples.Reading("Solo", .12) });

        Assert.True(fullHeight > waitingHeight, "A refresh must resize the waiting panel");
        Assert.True(form.Height < fullHeight, "A refresh must shrink the panel again");
    });

    [Fact]
    public void Rows_leave_room_for_the_scrollbar_and_never_overlap() => Sta.Run(() =>
    {
        using var form = new FlyoutForm();

        form.Render(Samples.All());

        var rows = Rows(form);
        Assert.Equal(Samples.All().Length, rows.Controls.Count);
        foreach (Control row in rows.Controls)
        {
            Assert.True(row.Width <= rows.ClientSize.Width - SystemInformation.VerticalScrollBarWidth,
                "Row exceeds the scrollbar gutter");
            var controls = row.Controls.Cast<Control>().OrderBy(c => c.Top).ToArray();
            for (var i = 1; i < controls.Length; i++)
            {
                Assert.True(controls[i].Top >= controls[i - 1].Bottom, "Overlapping labels or bars");
            }
            Assert.All(controls, c => Assert.True(c.Bottom <= row.Height, "Row clips its content"));
        }
    });

    [Fact]
    public void Every_window_with_a_percentage_gets_a_bar() => Sta.Run(() =>
    {
        using var form = new FlyoutForm();

        form.Render(new[] { Samples.Reading("Solo", .12) });

        var row = Rows(form).Controls[0];
        Assert.Equal(2, row.Controls.OfType<UsageBar>().Count());
        Assert.Contains(row.Controls.OfType<Label>(), l => l.Text.Contains("Weekly limit"));
    });

    [Fact]
    public void Count_only_window_is_shown_without_a_bar() => Sta.Run(() =>
    {
        using var form = new FlyoutForm();

        form.Render(new[]
        {
            new ProviderSnapshot("count", "Count", ProviderStatus.Ok,
                new[] { new LimitWindow("requests", "Requests", null, null, 7) }),
        });

        var row = Rows(form).Controls[0];
        Assert.Empty(row.Controls.OfType<UsageBar>());
        Assert.Contains(row.Controls.OfType<Label>(), l => l.Text.Contains("7 today"));
    });

    [Fact]
    public void Providers_follow_the_fixed_order() => Sta.Run(() =>
    {
        using var form = new FlyoutForm();

        form.Render(new[]
        {
            Samples.Reading("Antigravity", .1) with { Id = "gemini" },
            Samples.Reading("Claude Code (organization)", .1) with { Id = "claude" },
            Samples.Reading("Codex", .1) with { Id = "codex" },
            Samples.Reading("Claude Code (personal)", .1) with { Id = "claude-profile" },
        });

        var names = Rows(form).Controls.Cast<Control>()
            .Select(row => row.Controls.OfType<Label>().First().Text)
            .ToArray();
        Assert.Equal(new[] { "Codex", "Claude Code (personal)", "Claude Code (organization)", "Antigravity" }, names);
    });
}
