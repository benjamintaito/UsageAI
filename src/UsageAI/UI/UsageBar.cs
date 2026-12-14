namespace UsageAI.UI;

/// <summary>Painted explicitly so Windows themes cannot hide or animate a thin native progress bar.</summary>
public sealed class UsageBar : Control
{
    internal static readonly Color Track = Color.FromArgb(62, 62, 70);

    public double Fraction { get; }

    public UsageBar(double fraction)
    {
        Fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer, true);
        AccessibleRole = AccessibleRole.ProgressBar;
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Track);
        using var fill = new SolidBrush(TrayIconRenderer.BandColor(Fraction));
        var width = Fraction > 0 ? Math.Max(1, (int)Math.Round(Width * Fraction)) : 0;
        e.Graphics.FillRectangle(fill, 0, 0, width, Height);
    }
}
