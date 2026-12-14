using System.Runtime.InteropServices;
using UsageAI.Presentation;
using UsageAI.Providers;

namespace UsageAI.UI;

/// <summary>A tray popup that takes focus only in response to a user opening it.</summary>
public sealed class FlyoutForm : Form
{
    private readonly FlowLayoutPanel _rows;
    private readonly Label _title;
    private readonly Font _nameFont = new("Segoe UI", 9f, FontStyle.Bold);
    private readonly Font _bodyFont = new("Segoe UI", 9f);
    private readonly Font _titleFont = new("Segoe UI Semibold", 11f);
    private Point _anchor;
    private IReadOnlyList<ProviderSnapshot> _snapshots = Array.Empty<ProviderSnapshot>();
    private bool _rendering;

    public FlyoutForm()
    {
        Text = "UsageAI";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None; // Layout below uses the current monitor's DeviceDpi.
        BackColor = Color.FromArgb(32, 32, 36);
        DoubleBuffered = true;
        _title = new Label { Text = "UsageAI", ForeColor = Color.White, Font = _titleFont };
        _rows = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Color.Transparent,
        };
        Controls.Add(_rows);
        Controls.Add(_title);
        Deactivate += (_, _) => Hide();
    }

    private int Scale(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

    public void ShowNear(Point trayIconScreenLocation, IReadOnlyList<ProviderSnapshot> snapshots)
    {
        _anchor = trayIconScreenLocation;
        // Move onto the target monitor before the first Show creates the handle.
        Location = trayIconScreenLocation;
        Render(snapshots);
        Show();
        // Windows may deny foreground requests except following user input. This
        // is called only by the tray click, never by a background poll or startup.
        // Taking foreground lets Explorer dismiss its own overflow popup.
        SetForegroundWindow(Handle);
        Activate();
        Render(snapshots); // The first Show may have changed DeviceDpi.
    }

    public void Render(IReadOnlyList<ProviderSnapshot> snapshots)
    {
        _snapshots = snapshots;
        if (_rendering) return;
        _rendering = true;
        SuspendLayout();
        _rows.SuspendLayout();
        try
        {
            var workingArea = Screen.FromPoint(_anchor).WorkingArea;
            var gap = Scale(8);
            var inset = Scale(14);
            Width = Math.Min(Scale(340), Math.Max(1, workingArea.Width - 2 * gap));
            // Always reserve the scrollbar gutter: wrapping stays stable when
            // content grows beyond the height cap and scrolling becomes necessary.
            var rowWidth = Math.Max(1, Width - 2 * inset - SystemInformation.VerticalScrollBarWidth);
            var scrollOffset = _rows.VerticalScroll.Value;
            _rows.AutoScrollPosition = Point.Empty;
            foreach (var old in _rows.Controls.Cast<Control>().ToArray()) old.Dispose();

            if (snapshots.Count == 0)
                _rows.Controls.Add(MakeLabel("Waiting for the first reading…", _bodyFont, Color.Gainsboro, rowWidth));
            foreach (var snapshot in snapshots
                         .OrderBy(ProviderRank)
                         .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase))
                _rows.Controls.Add(BuildProviderRow(snapshot, rowWidth));

            var titleHeight = Scale(30);
            var contentHeight = _rows.Controls.Cast<Control>().Sum(c => c.Height + c.Margin.Vertical);
            Height = Math.Min(Math.Max(Scale(100), contentHeight + titleHeight + 2 * inset),
                Math.Min(Scale(480), Math.Max(1, workingArea.Height - 2 * gap)));
            _title.SetBounds(inset, inset, Width - 2 * inset, titleHeight);
            _rows.SetBounds(inset, inset + titleHeight, Width - 2 * inset,
                Math.Max(1, Height - titleHeight - 2 * inset));
            Location = FlyoutPlacement.Calculate(_anchor, Size, workingArea, gap);
            _rows.ResumeLayout(true);
            _rows.AutoScrollPosition = new Point(0, scrollOffset);
        }
        finally
        {
            _rows.ResumeLayout();
            ResumeLayout(true);
            _rendering = false;
        }
    }

    private static int ProviderRank(ProviderSnapshot snapshot) => snapshot.Id switch
    {
        "codex" => 0,
        var id when id.StartsWith("claude-", StringComparison.Ordinal) => 1,
        "claude" => 2,
        "gemini" => 3,
        _ => 100,
    };

    private Control BuildProviderRow(ProviderSnapshot snapshot, int width)
    {
        var panel = new Panel { Width = width, Margin = new Padding(0, Scale(5), 0, Scale(9)) };
        var name = MakeLabel(snapshot.DisplayName, _nameFont, Color.White, width);
        panel.Controls.Add(name);
        if (snapshot.Status == ProviderStatus.Ok)
        {
            var y = name.Bottom + Scale(4);
            foreach (var window in snapshot.Windows)
            {
                var text = MakeLabel(WindowLine(window), _bodyFont, Color.Gainsboro, width);
                text.Top = y;
                panel.Controls.Add(text);
                y = text.Bottom;
                if (window.UsedFraction is { } fraction && double.IsFinite(fraction))
                {
                    var bar = new UsageBar(fraction)
                    {
                        Location = new Point(0, y + Scale(6)), Size = new Size(width, Scale(7)),
                        AccessibleName = $"{snapshot.DisplayName}, {window.Label}: {Math.Clamp(fraction, 0, 1):P0} used",
                    };
                    panel.Controls.Add(bar);
                    y = bar.Bottom;
                }
                y += Scale(8);
            }

            if (snapshot.Windows.Count == 0)
            {
                var empty = MakeLabel("No usage windows reported", _bodyFont, Color.Gainsboro, width);
                empty.Top = y;
                panel.Controls.Add(empty);
                y = empty.Bottom + Scale(8);
            }

            panel.Height = y + Scale(3);
            return panel;
        }
        var status = StatusLine(snapshot);
        var label = MakeLabel(status.text, _bodyFont, status.color, width);
        label.Top = name.Bottom + Scale(4);
        panel.Controls.Add(label);
        var bottom = label.Bottom;
        panel.Height = bottom + Scale(3);
        return panel;
    }

    private static string WindowLine(LimitWindow window)
    {
        var value = window.UsedFraction is { } fraction && double.IsFinite(fraction)
            ? $"{Math.Clamp(fraction, 0, 1) * 100:0}% used"
            : window.UsedCount is { } count ? $"{count} today" : "No percentage available";
        var reset = window.ResetsAt is { } at ? $" · resets {FormatRelative(at)}" : "";
        return $"{window.Label}: {value}{reset}";
    }

    private static LimitWindow? Headline(ProviderSnapshot snapshot) =>
        snapshot.Windows.FirstOrDefault(w => w.Id == snapshot.HeadlineId) ?? snapshot.Windows.FirstOrDefault();

    private Label MakeLabel(string text, Font font, Color color, int width)
    {
        var label = new Label
        {
            Text = text, Font = font, ForeColor = color, AutoSize = false,
            UseMnemonic = false, Margin = Padding.Empty, Width = width,
        };
        label.Height = TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height + Scale(2);
        return label;
    }

    private static (string text, Color color) StatusLine(ProviderSnapshot snapshot)
    {
        if (snapshot.Status == ProviderStatus.RateLimited && snapshot.NextAttemptAt is { } next)
        {
            var wait = next - DateTimeOffset.UtcNow;
            var minutes = Math.Max(1, Math.Ceiling(wait.TotalMinutes));
            return ($"Usage check temporarily rate-limited (429).\nThis does not mean your quota is exhausted.\nNext attempt in {minutes:0} min.",
                Color.FromArgb(230, 200, 120));
        }
        if (snapshot.Status == ProviderStatus.Ok)
        {
            var headline = Headline(snapshot);
            if (headline is null) return ("No usage windows reported", Color.Gainsboro);
            var reset = headline.ResetsAt is { } at ? $" · resets {FormatRelative(at)}" : "";
            var value = headline.UsedFraction is { } fraction && double.IsFinite(fraction)
                ? $"{Math.Clamp(fraction, 0, 1) * 100:0}% used"
                : headline.UsedCount is { } count ? $"{count} today" : "No percentage available";
            return ($"{headline.Label}: {value}{reset}", Color.Gainsboro);
        }
        return (snapshot.Message ?? "No data", snapshot.Status == ProviderStatus.Error
            ? Color.FromArgb(229, 120, 120) : Color.FromArgb(230, 200, 120));
    }

    private static string FormatRelative(DateTimeOffset at)
    {
        var delta = at - DateTimeOffset.Now;
        if (delta <= TimeSpan.Zero) return "soon";
        if (delta.TotalMinutes < 1) return "in less than 1m";
        if (delta.TotalHours < 1) return $"in {(int)delta.TotalMinutes}m";
        if (delta.TotalDays < 1) return $"in {(int)delta.TotalHours}h";
        return $"in {(int)delta.TotalDays}d";
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
        Hide();
        return true;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Render(_snapshots);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Color.FromArgb(68, 68, 75));
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { _nameFont.Dispose(); _bodyFont.Dispose(); _titleFont.Dispose(); }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
}
