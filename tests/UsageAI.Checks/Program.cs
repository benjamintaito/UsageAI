using UsageAI;
using UsageAI.Providers;
using UsageAI.UI;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        CheckPlacement();
        CheckLayoutAndBars();
        CheckQuotaLabels();
        ClaudeProfileChecks.Run();
        UsageBackoffChecks.Run();
        Console.WriteLine("PASS: positioning, refresh sizing, wrapping, scroll width, progress pixels, startup handle.");
        if (args.Contains("--render")) RenderPanel(false);
        if (args.Contains("--render-live")) RenderPanel(true);
        if (!args.Contains("--check")) ShowPreview();
    }

    private static void CheckQuotaLabels()
    {
        Require(AntigravityBridge.LabelForBucket("gemini-5h", "Gemini Models") ==
            "Gemini Models · límite de 5h", "Antigravity 5h bucket must be explicit");
        Require(AntigravityBridge.LabelForBucket("gemini-weekly", "Gemini Models") ==
            "Gemini Models · límite semanal", "Antigravity weekly bucket must be explicit");
        Require(AntigravityBridge.LabelForBucket("unknown", "Otro") == "Otro",
            "Unknown periods must not be invented");
        var ordered = AntigravityBridge.OrderWindows(new[]
        {
            new LimitWindow("gemini-weekly", "Gemini semanal", 0, null),
            new LimitWindow("gemini-5h", "Gemini 5h", 0, null),
            new LimitWindow("3p-weekly", "3p semanal", 0, null),
            new LimitWindow("3p-5h", "3p 5h", 0, null),
        });
        Require(ordered.Select(w => w.Id).SequenceEqual(new[]
            { "gemini-5h", "gemini-weekly", "3p-5h", "3p-weekly" }),
            "Antigravity must put 5h before weekly inside each model group");
    }

    private static void RenderPanel(bool live)
    {
        Directory.CreateDirectory("artifacts");
        using var form = new FlyoutForm();
        IReadOnlyList<ProviderSnapshot> readings = new[] { Samples()[0], Samples()[1], Samples()[5] };
        if (live)
        {
            using var store = new UsageStore(TimeSpan.FromSeconds(60));
            store.RefreshAsync().GetAwaiter().GetResult();
            readings = store.Latest;
            foreach (var reading in readings)
            {
                Console.WriteLine($"{reading.DisplayName}: {reading.Status}");
                foreach (var window in reading.Windows)
                    Console.WriteLine($"  {window.Id} | {window.Label} | {window.UsedFraction:P0} | reset={window.ResetsAt:u}");
            }
        }
        var work = Screen.PrimaryScreen!.WorkingArea;
        form.ShowNear(new Point(work.Right - 30, work.Bottom), readings);
        Application.DoEvents();
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        var path = live ? "artifacts/flyout-live.png" : "artifacts/flyout-layout.png";
        bitmap.Save(path);
        form.Hide();
        Console.WriteLine($"Rendered {path} ({(live ? "live" : "simulated")} data).");
    }

    private static ProviderSnapshot Reading(string name, double value) => new(name, name, ProviderStatus.Ok,
        new[]
        {
            new LimitWindow("session", "Sesión actual", value, DateTimeOffset.Now.AddMinutes(42)),
            new LimitWindow("weekly", "Límite semanal", Math.Min(1, value + .13), DateTimeOffset.Now.AddDays(4)),
        });

    private static ProviderSnapshot[] Samples() => new[]
    {
        Reading("Prueba 0%", 0), Reading("Prueba 12%", .12), Reading("Prueba 75%", .75),
        Reading("Prueba 95%", .95), Reading("Prueba 100%", 1),
        ProviderSnapshot.Expired("expired", "Prueba de mensaje largo",
            "El token expiró; se refrescará solo la próxima vez que uses Claude Code. Este mensaje debe verse completo sin pisar la fila siguiente."),
    };

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void CheckPlacement()
    {
        foreach (var work in new[] { new Rectangle(0, 0, 1920, 1032), new Rectangle(-1280, -300, 1280, 984), new Rectangle(40, 48, 720, 500) })
        foreach (var anchor in new[] { new Point(work.Left, work.Top), new Point(work.Right, work.Top),
                     new Point(work.Left, work.Bottom), new Point(work.Right, work.Bottom),
                     new Point(work.Right - 60, work.Bottom - 120) })
        {
            var size = new Size(340, 400);
            var at = FlyoutPlacement.Calculate(anchor, size, work, 8);
            Require(work.Contains(new Rectangle(at, size)), "Popup exceeds working area");
            if (anchor.Y == work.Top) Require(at.Y >= anchor.Y + 8, "Top taskbar must open below");
        }
    }

    private static void CheckLayoutAndBars()
    {
        using var form = new FlyoutForm();
        Require(!form.IsHandleCreated, "Flyout must not have a handle at startup");
        form.Render(Array.Empty<ProviderSnapshot>());
        var emptyHeight = form.Height;
        form.Render(Samples());
        var expandedHeight = form.Height;
        Require(form.Height > emptyHeight, "Refresh must resize waiting panel");
        var rows = form.Controls.OfType<FlowLayoutPanel>().Single();
        foreach (Control row in rows.Controls)
        {
            Require(row.Width <= rows.ClientSize.Width - SystemInformation.VerticalScrollBarWidth, "Row exceeds scrollbar gutter");
            var controls = row.Controls.Cast<Control>().OrderBy(c => c.Top).ToArray();
            for (var i = 1; i < controls.Length; i++) Require(controls[i].Top >= controls[i - 1].Bottom, "Overlapping labels/bar");
            Require(controls.All(c => c.Bottom <= row.Height), "Row clips content");
        }
        form.Render(new[] { Reading("Solo", .12) });
        Require(form.Height < expandedHeight, "Refresh must shrink panel again");
        var singleRow = form.Controls.OfType<FlowLayoutPanel>().Single().Controls[0];
        Require(singleRow.Controls.OfType<UsageBar>().Count() == 2, "Every reported usage window must have a bar");
        Require(singleRow.Controls.OfType<Label>().Any(l => l.Text.Contains("Límite semanal")), "Weekly window must be visible");
        form.Render(new[] { new ProviderSnapshot("count", "Conteo", ProviderStatus.Ok,
            new[] { new LimitWindow("requests", "Solicitudes", null, null, 7) }) });
        singleRow = form.Controls.OfType<FlowLayoutPanel>().Single().Controls[0];
        Require(singleRow.Controls.OfType<UsageBar>().Count() == 0 &&
            singleRow.Controls.OfType<Label>().Any(l => l.Text.Contains("7 hoy")), "Count-only windows must remain honest and visible");

        form.Render(new[]
        {
            Reading("Antigravity", .1) with { Id = "gemini" },
            Reading("Claude Code (organización)", .1) with { Id = "claude" },
            Reading("Codex", .1) with { Id = "codex" },
            Reading("Claude Code (personal)", .1) with { Id = "claude-profile" },
        });
        var providerNames = form.Controls.OfType<FlowLayoutPanel>().Single().Controls.Cast<Control>()
            .Select(row => row.Controls.OfType<Label>().First().Text).ToArray();
        Require(providerNames.SequenceEqual(new[] { "Codex", "Claude Code (personal)", "Claude Code (organización)", "Antigravity" }),
            "Providers must follow the requested fixed order");
        foreach (var value in new[] { 0d, .12, .75, .95, 1d })
        {
            using var bar = new UsageBar(value) { Size = new Size(100, 8) };
            using var bitmap = new Bitmap(100, 8);
            bar.DrawToBitmap(bitmap, new Rectangle(0, 0, 100, 8));
            var filled = Enumerable.Range(0, 100).Count(x => bitmap.GetPixel(x, 4).ToArgb() != Color.FromArgb(62, 62, 70).ToArgb());
            Require(filled == (int)Math.Round(value * 100), $"Incorrect painted fraction: {value}");
        }
    }

    private static void ShowPreview()
    {
        using var host = new Form { Text = "UsageAI — revisión visual", Size = new Size(460, 220), StartPosition = FormStartPosition.CenterScreen };
        using var flyout = new FlyoutForm();
        using var store = new UsageStore(TimeSpan.FromSeconds(60));
        var samples = new Button { Text = "Abrir barras de prueba (datos simulados)", Dock = DockStyle.Top, Height = 48 };
        var live = new Button { Text = "Abrir panel con lecturas reales", Dock = DockStyle.Top, Height = 48 };
        var status = new Label { Text = "Pruebas de distribución: OK", Dock = DockStyle.Fill, Padding = new Padding(12) };
        void Open(IReadOnlyList<ProviderSnapshot> readings)
        {
            var work = Screen.FromControl(host).WorkingArea;
            flyout.ShowNear(new Point(work.Right - 30, work.Bottom + 15), readings);
        }
        samples.Click += (_, _) => Open(Samples());
        live.Click += async (_, _) =>
        {
            live.Enabled = false;
            status.Text = "Consultando providers…";
            await store.RefreshAsync();
            live.Enabled = true;
            status.Text = "Lecturas reales recibidas";
            Open(store.Latest);
        };
        host.Controls.Add(status);
        host.Controls.Add(live);
        host.Controls.Add(samples);
        Application.Run(host);
    }
}
