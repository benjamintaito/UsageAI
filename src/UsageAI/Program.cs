using UsageAI.Providers;
using UsageAI.UI;

namespace UsageAI;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApplicationContext());
    }
}

/// <summary>
/// Owns the tray icon, the flyout, and the polling loop's lifetime. There is
/// no main window — the process lives entirely as a <see cref="NotifyIcon"/>
/// until "Exit" is chosen.
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _trayIcon;
    private readonly FlyoutForm _flyout = new();
    private readonly UsageStore _store = new(TimeSpan.FromSeconds(60), ExperimentalProviders.Create);
    private readonly ToolStripMenuItem _startupMenuItem;
    private readonly SynchronizationContext _uiContext;
    private bool _disposed;

    public TrayApplicationContext()
    {
        var menu = new ContextMenuStrip();
        var refreshItem = new ToolStripMenuItem("Refresh now", null, async (_, _) => await _store.RefreshAsync());
        _startupMenuItem = new ToolStripMenuItem("Start with Windows", null, OnToggleStartup)
        {
            Checked = StartupManager.IsEnabled(),
        };
        var exitItem = new ToolStripMenuItem("Exit", null, (_, _) => ExitThread());

        menu.Items.Add(refreshItem);
        menu.Items.Add(_startupMenuItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "UsageAI — waiting for the first reading…",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _trayIcon.MouseClick += OnTrayIconClick;

        // Marshal both the NotifyIcon and form updates on the UI thread.
        // WinForms' message-only dispatcher never creates the flyout handle
        // and cannot become a visible/foreground window at startup.
        _uiContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _store.SnapshotsUpdated += OnSnapshotsUpdated;

        _store.Start();
    }

    private void OnSnapshotsUpdated(object? sender, EventArgs e) =>
        _uiContext.Post(_ => { if (!_disposed) UpdateTrayVisuals(); }, null);

    private void OnTrayIconClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var cursor = Cursor.Position;
        _flyout.ShowNear(cursor, _store.Latest);
    }

    private void OnToggleStartup(object? sender, EventArgs e)
    {
        var enable = !StartupManager.IsEnabled();
        StartupManager.SetEnabled(enable);
        _startupMenuItem.Checked = enable;
    }

    private void UpdateTrayVisuals()
    {
        var snapshots = _store.Latest;

        var previousIcon = _trayIcon.Icon;
        _trayIcon.Icon = TrayIconRenderer.Render(snapshots);
        previousIcon?.Dispose();

        _trayIcon.Text = TrayIconRenderer.TooltipFor(snapshots);

        if (_flyout.IsHandleCreated && _flyout.Visible)
        {
            _flyout.Render(snapshots);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            _store.SnapshotsUpdated -= OnSnapshotsUpdated;
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _flyout.Dispose();
            _store.Dispose();
        }
        base.Dispose(disposing);
    }
}
