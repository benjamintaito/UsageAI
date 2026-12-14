using UsageAI.Providers;
using UsageAI.UI;

namespace UsageAI.Tests;

public sealed class DrawingTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(.12)]
    [InlineData(.75)]
    [InlineData(.95)]
    [InlineData(1)]
    public void Usage_bar_fills_exactly_its_fraction(double fraction) => Sta.Run(() =>
    {
        using var bar = new UsageBar(fraction) { Size = new Size(100, 8) };
        using var bitmap = new Bitmap(100, 8);

        bar.DrawToBitmap(bitmap, new Rectangle(0, 0, 100, 8));

        var filled = Enumerable.Range(0, 100).Count(x => bitmap.GetPixel(x, 4).ToArgb() != UsageBar.Track.ToArgb());
        Assert.Equal((int)Math.Round(fraction * 100), filled);
    });

    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(-1, 0)]
    [InlineData(7, 1)]
    public void Usage_bar_clamps_values_it_cannot_draw(double fraction, double expected) => Sta.Run(() =>
    {
        using var bar = new UsageBar(fraction);

        Assert.Equal(expected, bar.Fraction);
    });

    [Fact]
    public void Tray_icon_renders_for_every_state_and_releases_its_handle() => Sta.Run(() =>
    {
        IReadOnlyList<ProviderSnapshot>[] states =
        [
            Array.Empty<ProviderSnapshot>(),
            Samples.All(),
            [ProviderSnapshot.NeedsAuth("codex", "Codex", "Sign in")],
            [Samples.Reading("Codex", .95), ProviderSnapshot.Failed("claude", "Claude Code", "boom")],
        ];

        // Far more renders than a leaked handle per render would allow.
        for (var i = 0; i < 12_000; i++)
        {
            using var icon = TrayIconRenderer.Render(states[i % states.Length]);
            Assert.Equal(32, icon.Icon.Width);
        }
    });

    [Fact]
    public void Tray_icon_can_be_disposed_twice() => Sta.Run(() =>
    {
        var icon = TrayIconRenderer.Render(Samples.All());

        icon.Dispose();
        icon.Dispose();
    });
}
