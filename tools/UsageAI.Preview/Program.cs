using UsageAI;
using UsageAI.Providers;
using UsageAI.UI;

// Development tool for looking at the panel without waiting for real data.
//
//   UsageAI.Preview                      review window with buttons
//   UsageAI.Preview --render [file.png]  save the panel with sample data
//   UsageAI.Preview --render-live [file] save the panel with this machine's real readings
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        var mode = args.FirstOrDefault();
        switch (mode)
        {
            case null:
                ShowReviewWindow();
                return 0;
            case "--render":
                Render(Samples(), args.ElementAtOrDefault(1) ?? "flyout-sample.png");
                return 0;
            case "--render-live":
                Render(LiveReadings(), args.ElementAtOrDefault(1) ?? "flyout-live.png");
                return 0;
            default:
                MessageBox.Show("Usage: UsageAI.Preview [--render [file.png] | --render-live [file.png]]",
                    "UsageAI preview");
                return 1;
        }
    }

    private static ProviderSnapshot Reading(string id, string name, double session, double weekly) =>
        new(id, name, ProviderStatus.Ok,
            new[]
            {
                new LimitWindow("session", "Current session", session, DateTimeOffset.Now.AddMinutes(42)),
                new LimitWindow("weekly", "Weekly limit", weekly, DateTimeOffset.Now.AddDays(4)),
            });

    private static IReadOnlyList<ProviderSnapshot> Samples() =>
    [
        Reading("codex", "Codex", .12, .25),
        Reading("claude-sample", "Claude Code (personal)", .75, .88),
        Reading("claude", "Claude Code (organization)", .95, 1),
        ProviderSnapshot.Expired("sample-expired", "Long message",
            "The token expired; it will refresh only the next time you use Claude Code. " +
            "This message must render in full without overlapping the next row."),
    ];

    private static IReadOnlyList<ProviderSnapshot> LiveReadings()
    {
        using var store = new UsageStore(TimeSpan.FromSeconds(60));
        store.RefreshAsync().GetAwaiter().GetResult();
        return store.Latest;
    }

    private static void Render(IReadOnlyList<ProviderSnapshot> readings, string path)
    {
        using var form = new FlyoutForm();
        var work = Screen.PrimaryScreen!.WorkingArea;
        form.ShowNear(new Point(work.Right - 30, work.Bottom), readings);
        Application.DoEvents();
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        form.Hide();

        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        bitmap.Save(fullPath);
    }

    private static void ShowReviewWindow()
    {
        using var host = new Form
        {
            Text = "UsageAI — visual review",
            Size = new Size(460, 220),
            StartPosition = FormStartPosition.CenterScreen,
        };
        using var flyout = new FlyoutForm();
        using var store = new UsageStore(TimeSpan.FromSeconds(60));
        var samples = new Button { Text = "Open panel with sample data", Dock = DockStyle.Top, Height = 48 };
        var live = new Button { Text = "Open panel with live readings", Dock = DockStyle.Top, Height = 48 };
        var status = new Label { Text = "Pick a data source.", Dock = DockStyle.Fill, Padding = new Padding(12) };

        void Open(IReadOnlyList<ProviderSnapshot> readings)
        {
            var work = Screen.FromControl(host).WorkingArea;
            flyout.ShowNear(new Point(work.Right - 30, work.Bottom + 15), readings);
        }

        samples.Click += (_, _) => Open(Samples());
        live.Click += async (_, _) =>
        {
            live.Enabled = false;
            status.Text = "Querying providers…";
            await store.RefreshAsync();
            live.Enabled = true;
            status.Text = "Live readings received.";
            Open(store.Latest);
        };
        host.Controls.Add(status);
        host.Controls.Add(live);
        host.Controls.Add(samples);
        Application.Run(host);
    }
}
