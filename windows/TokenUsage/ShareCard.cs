using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TokenUsage;

/// <summary>The 1200x675 image behind "Copy image". It never shows project names, paths or user names.</summary>
public static class ShareCard
{
    public const int W = 1200;
    public const int H = 675;
    const double M = 64;

    /// <summary>Renders the card at 96 dpi, so the bitmap is exactly 1200x675 pixels.</summary>
    public static BitmapSource Render(Insights ins, IReadOnlyList<UsageRow> rows, string symbol, DataMode mode, DateTime now)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) Draw(dc, ins, rows, symbol, mode, now);
        var bmp = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Puts the image on the clipboard; retries when another program holds the clipboard.</summary>
    public static bool CopyToClipboard(BitmapSource image)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetImage(image);
                return true;
            }
            catch (ExternalException)
            {
                System.Threading.Thread.Sleep(30 * (attempt + 1));
            }
        }
        return false;
    }

    static void Draw(DrawingContext dc, Insights ins, IReadOnlyList<UsageRow> rows, string symbol, DataMode mode, DateTime now)
    {
        const double dpi = 1.0;
        var bg = Theme.Brush(Theme.Rgb(0.035, 0.035, 0.04));
        dc.DrawRectangle(bg, null, new Rect(0, 0, W, H));
        dc.DrawRectangle(null, Ink.FrozenPen(Theme.White(0.08), 2), new Rect(1, 1, W - 2, H - 2));

        var hasData = rows.Count > 0 || ins.Spent > 0 || ins.Requests > 0;
        var manual = mode == DataMode.Manual || !ins.HasHistory || ins.Slots.Count == 0;

        // Header.
        var title = Theme.Text("Token Usage", 28, FontWeights.SemiBold, Theme.White(0.95), dpi);
        dc.DrawText(title, new Point(M, 50));
        var when = ins.Period.Title() + "  \u00B7  " + InsightsText.Range(ins, true);
        var whenText = Ink.Fit(when, 22, FontWeights.Normal, Theme.White(0.62), dpi, W - 2 * M - title.Width - 40);
        Ink.Right(dc, whenText, W - M, 50 + title.Height / 2);
        if (mode == DataMode.Demo)
        {
            var tag = Theme.Text("Sample data", 18, FontWeights.Medium, Theme.White(0.75), dpi);
            var tr = new Rect(M + title.Width + 18, 50 + (title.Height - 32) / 2, tag.Width + 28, 32);
            dc.DrawRoundedRectangle(Theme.White(0.1), null, tr, 16, 16);
            Ink.Center(dc, tag, tr.Left + tr.Width / 2, tr.Top + tr.Height / 2);
        }

        // Total, tokens and requests.
        var total = Ink.Fit(InsightsText.Money(ins.Spent, symbol), 124, FontWeights.SemiBold, Brushes.White, dpi, 620, 0.5);
        dc.DrawText(total, new Point(M - 4, 104));
        var stats = Fmt.Tokens(ins.Tokens) + " tokens    \u00B7    " + Fmt.Count(ins.Requests) + " "
                    + InsightsText.Plural(ins.Requests, "request", "requests");
        var statsText = Ink.Fit(stats, 28, FontWeights.Normal, Theme.White(0.75), dpi, 620);
        dc.DrawText(statsText, new Point(M, 262));

        // Chart.
        var chartArea = new Rect(M, 336, 620, 262);
        if (!hasData)
        {
            var msg = Theme.Text("No usage " + InsightsText.PeriodWord(ins.Period), 24, FontWeights.Normal, Theme.White(0.6), dpi);
            dc.DrawText(msg, new Point(M, 400));
        }
        else if (manual)
        {
            var msg = Theme.Text("Manual mode: totals only", 24, FontWeights.Normal, Theme.White(0.6), dpi);
            dc.DrawText(msg, new Point(M, 400));
        }
        else
        {
            var style = new BarChartStyle
            {
                PeakBand = 28, AxisGap = 8, AxisBand = 26, Gap = 4, Radius = 6, MaxBarWidth = 64, LabelSize = 18,
            };
            BarChart.Draw(dc, chartArea, ins.Slots, ins.Period, now, symbol, style, dpi, null, -1);
        }

        // Top models.
        var x0 = 744.0;
        var colW = W - M - x0;
        var heading = Theme.Text("Top models", 22, FontWeights.Medium, Theme.White(0.62), dpi);
        dc.DrawText(heading, new Point(x0, 112));

        var list = rows.Where(r => r.Spent > 0).OrderByDescending(r => r.Spent).Take(5).ToList();
        var sum = rows.Sum(r => r.Spent);
        for (var i = 0; i < list.Count; i++)
        {
            var r = list[i];
            var top = 168 + i * 80;
            var share = sum > 0 ? r.Spent / sum : 0;
            var c = new Point(x0 + 16, top + 18);
            dc.DrawEllipse(Theme.Brush(Theme.PaletteColor(r.ColorIndex), 0.92), null, c, 16, 16);
            Icons.Draw(dc, r.Icon, c, 18, Brushes.Black, 1.3);

            var spend = Theme.Text(InsightsText.Money(r.Spent, symbol), 26, FontWeights.SemiBold, Brushes.White, dpi);
            Ink.Right(dc, spend, x0 + colW, top + 18);
            var name = Ink.Fit(r.Name, 26, FontWeights.Medium, Theme.White(0.92), dpi, colW - 44 - spend.Width - 16);
            Ink.Left(dc, name, x0 + 44, top + 18);

            var barL = x0 + 44;
            var barW = colW - 44 - 84;
            var barY = top + 46;
            dc.DrawRoundedRectangle(Theme.White(0.1), null, new Rect(barL, barY, barW, 8), 4, 4);
            if (share > 0)
                dc.DrawRoundedRectangle(Theme.Brush(Theme.PaletteColor(r.ColorIndex)), null,
                                        new Rect(barL, barY, Math.Max(8, barW * Math.Min(1, share)), 8), 4, 4);
            var pct = Theme.Text(Fmt.Percent(share), 20, FontWeights.Normal, Theme.White(0.62), dpi);
            Ink.Right(dc, pct, x0 + colW, barY + 4);
        }

        // Footer.
        var foot = Theme.Text("Estimated at API list prices", 20, FontWeights.Normal, Theme.White(0.55), dpi);
        dc.DrawText(foot, new Point(M, H - 50));
    }
}
