using UsageAI.Presentation;
using UsageAI.Providers;
using UsageAI.UI;

namespace UsageAI;

internal static class Program
{
    // Per user session: two people signed in to the same PC each get their own icon.
    private const string SingleInstanceMutexName = @"Local\UsageAI.SingleInstance";

    [STAThread]
    private static void Main()
    {
        // A second copy would add a second tray icon and double the requests
        // to each usage endpoint, so it leaves quietly.
        using var singleInstance = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance) return;

        ApplicationConfiguration.Initialize();

        // Disposing the context removes the tray icon right away. Without it
        // the icon lingers in the tray until the pointer passes over it.
        using var context = new TrayApplicationContext();
        Application.Run(context);
    }
}

/// <summary>
/// Owns the tray icon, the flyout, and the polling loop's lifetime. There is
/// no main window: the process lives entirely as a <see cref="NotifyIcon"/>
/// until "Exit" is chosen.
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _trayIcon;
    private readonly ContextMenuStrip _menu;
    private readonly FlyoutForm _flyout = new();
    private readonly UsageStore _store = new(TimeSpan.FromSeconds(60), ExperimentalProviders.Create);
    private readonly ToolStripMenuItem _startupMenuItem;
    private readonly SynchronizationContext _uiContext;
    private TrayIcon _icon;
    private bool _disposed;

    public TrayApplicationContext()
    {
        _menu = new ContextMenuStrip();
        var refreshItem = new ToolStripMenuItem("Refresh now", null, (_, _) => _ = _store.RefreshAsync());
        _startupMenuItem = new ToolStripMenuItem("Start with Windows", null, OnToggleStartup)
        {
            Checked = StartupManager.IsEnabled(),
        };
        var exitItem = new ToolStripMenuItem("Exit", null, (_, _) => ExitThread());

        _menu.Items.Add(refreshItem);
        _menu.Items.Add(_startupMenuItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _icon = TrayIconRenderer.Render(Array.Empty<ProviderSnapshot>());
        _trayIcon = new NotifyIcon
        {
            Icon = _icon.Icon,
            Text = UsageText.TooltipWaiting,
            Visible = true,
            ContextMenuStrip = _menu,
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
        try
        {
            StartupManager.SetEnabled(!StartupManager.IsEnabled());
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // The Run key can be locked down by policy; say so instead of crashing.
            MessageBox.Show($"Could not change the startup setting: {ex.Message}", "UsageAI",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        _startupMenuItem.Checked = StartupManager.IsEnabled();
    }

    private void UpdateTrayVisuals()
    {
        var snapshots = _store.Latest;

        // Swap first, then destroy the old icon: each render owns a native
        // icon handle, and a process only gets ten thousand of them.
        var previous = _icon;
        _icon = TrayIconRenderer.Render(snapshots);
        _trayIcon.Icon = _icon.Icon;
        previous.Dispose();

        _trayIcon.Text = UsageText.Tooltip(snapshots);

        if (_flyout.IsHandleCreated && _flyout.Visible)
        {
            _flyout.Render(snapshots);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _store.SnapshotsUpdated -= OnSnapshotsUpdated;
            _store.Dispose();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _icon.Dispose();
            _menu.Dispose();
            _flyout.Dispose();
        }
        base.Dispose(disposing);
    }
}
