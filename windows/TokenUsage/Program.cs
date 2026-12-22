using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace TokenUsage;

public static class Program
{
    [STAThread]
    public static int Main()
    {
        using var mutex = new Mutex(true, @"Local\TokenUsage.SingleInstance", out var first);
        if (!first) return 0;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // A widget should survive a one-off failure (a clipboard or display hiccup) instead of vanishing.
        app.DispatcherUnhandledException += (_, e) => e.Handled = true;
        TaskScheduler.UnobservedTaskException += (_, e) => e.SetObserved();
        var model = new AppModel();
        var window = new MainWindow(model);
        using var tray = MakeTray(model);
        app.Exit += (_, _) =>
        {
            tray.Visible = false;
            model.Dispose();
        };

        window.Show();
        model.Start();
        return app.Run();
    }

    static Forms.NotifyIcon MakeTray(AppModel model)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Insights", null, (_, _) => model.OpenInsights());
        menu.Items.Add("Settings", null, (_, _) => model.OpenSettings());
        menu.Items.Add("Refresh", null, (_, _) => model.Refresh());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit Token Usage", null, (_, _) => Application.Current.Shutdown());

        var tray = new Forms.NotifyIcon
        {
            Text = "Token Usage",
            Icon = TrayIcon(),
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.MouseClick += (_, e) =>
        {
            if (e.Button != Forms.MouseButtons.Left) return;
            if (model.CurrentPhase == AppModel.Phase.Settings) model.CloseSettings();
            else model.OpenSettings();
        };
        return tray;
    }

    /// <summary>Three small rings, drawn at runtime so the repo needs no binary icon.</summary>
    static Drawing.Icon TrayIcon()
    {
        const int S = 32;
        using var bmp = new Drawing.Bitmap(S, S);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);
            using var track = new Drawing.Pen(Drawing.Color.FromArgb(90, 255, 255, 255), 3);
            using var arc = new Drawing.Pen(Drawing.Color.White, 3)
            {
                StartCap = Drawing.Drawing2D.LineCap.Round,
                EndCap = Drawing.Drawing2D.LineCap.Round,
            };
            var rects = new[] { new Drawing.Rectangle(3, 3, 26, 26), new Drawing.Rectangle(9, 9, 14, 14) };
            var sweeps = new[] { 250f, 150f };
            for (var i = 0; i < rects.Length; i++)
            {
                g.DrawEllipse(track, rects[i]);
                g.DrawArc(arc, rects[i], -90, sweeps[i]);
            }
        }
        var handle = bmp.GetHicon();
        return (Drawing.Icon)Drawing.Icon.FromHandle(handle).Clone();
    }
}
