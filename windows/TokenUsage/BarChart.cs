using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace TokenUsage;

/// <summary>Small text-drawing helpers shared by the Insights panel and the share card.</summary>
public static class Ink
{
    public static void Left(DrawingContext dc, FormattedText t, double x, double cy) =>
        dc.DrawText(t, new Point(x, cy - t.Height / 2));

    public static void Right(DrawingContext dc, FormattedText t, double right, double cy) =>
        dc.DrawText(t, new Point(right - t.Width, cy - t.Height / 2));

    public static void Center(DrawingContext dc, FormattedText t, double cx, double cy) =>
        dc.DrawText(t, new Point(cx - t.Width / 2, cy - t.Height / 2));

    /// <summary>Text that shrinks to at most 70% of its size to fit, then gets an ellipsis.</summary>
    public static FormattedText Fit(string s, double size, FontWeight weight, Brush brush, double dpi, double maxW, double minScale = 0.7)
    {
        var t = Theme.Text(s, size, weight, brush, dpi);
        if (maxW < 1) maxW = 1;
        if (t.Width > maxW && t.Width > 0) t.SetFontSize(Math.Max(size * minScale, size * maxW / t.Width));
        if (t.Width > maxW) t.MaxTextWidth = maxW;
        return t;
    }

    public static Pen FrozenPen(Brush brush, double thickness)
    {
        var p = new Pen(brush, thickness);
        p.Freeze();
        return p;
    }
}

/// <summary>Number and date wording used by the panel and the share card.</summary>
public static class InsightsText
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Money for a headline: tiny non-zero amounts read "&lt;$0.01" instead of "$0.00".</summary>
    public static string Money(double v, string symbol)
    {
        if (v > 0 && v < 0.005) return "<" + symbol + "0.01";
        return Fmt.Money(v, symbol);
    }

    public static string Plural(int n, string one, string many) => n == 1 ? one : many;

    public static string PeriodWord(Period p) => p switch
    {
        Period.Today => "today",
        Period.Week => "in the last 7 days",
        _ => "in the last 30 days",
    };

    static void SpanOf(Insights ins, out DateTime first, out DateTime last)
    {
        if (ins.Slots.Count > 0)
        {
            first = ins.Slots[0].Start;
            last = ins.Slots[ins.Slots.Count - 1].End.AddSeconds(-1);
            if (last < first) last = first;
        }
        else
        {
            last = DateTime.Today;
            first = last.AddDays(-(ins.Period.Days() - 1));
        }
    }

    /// <summary>"Tue 22 Dec" for today, "24 Nov – 22 Dec" for a range; the long form adds weekday and year.</summary>
    public static string Range(Insights ins, bool longForm)
    {
        SpanOf(ins, out var a, out var b);
        if (ins.Period == Period.Today) return a.ToString(longForm ? "dddd d MMMM yyyy" : "ddd d MMM", Inv);
        return a.ToString("d MMM", Inv) + " \u2013 " + b.ToString(longForm ? "d MMM yyyy" : "d MMM", Inv);
    }

    /// <summary>The change against the previous stretch. dir: 1 up, -1 down, 0 flat or no triangle.</summary>
    public static bool Change(Insights ins, out int dir, out string text)
    {
        dir = 0;
        text = "";
        if (!ins.HasHistory || ins.Previous == null || ins.Period == Period.Month) return false;
        var prev = ins.Previous.Value;
        var today = ins.Period == Period.Today;
        if (prev <= 0)
        {
            if (ins.Spent <= 0) return false;
            text = "No spend " + (today ? "yesterday by now" : "in the previous 7 days");
            return true;
        }
        var delta = ins.Spent - prev;
        var pct = Math.Abs(delta) / prev * 100;
        if (pct < 0.5)
        {
            text = "Same as " + (today ? "yesterday by now" : "the previous 7 days");
            return true;
        }
        dir = delta > 0 ? 1 : -1;
        var p = pct >= 1000 ? ">999%" : Math.Round(pct, MidpointRounding.AwayFromZero).ToString("0", Inv) + "%";
        text = p + " vs " + (today ? "yesterday by now" : "previous 7 days");
        return true;
    }

    public static string? ForecastLine(Insights ins, string symbol)
    {
        if (!ins.HasHistory || ins.Forecast == null) return null;
        var f = ins.Forecast.Value;
        var v = Fmt.MoneyShort(f.Value, symbol);
        switch (f.Kind)
        {
            case ForecastKind.EndOfDay: return "On pace for " + v + " today";
            case ForecastKind.Per30Days: return "\u2248 " + v + " / 30 days";
            default: return "\u2248 " + v + " / day";
        }
    }

    public static string SlotTitle(Slot s, Period p)
    {
        if (p == Period.Today) return s.Start.ToString("h tt", Inv) + " \u2013 " + s.End.ToString("h tt", Inv);
        return s.Start.ToString("ddd d MMM", Inv);
    }
}

/// <summary>How a bar chart is laid out inside its area. Sizes are in device-independent pixels.</summary>
public sealed class BarChartStyle
{
    /// <summary>Room above the plot for the peak label.</summary>
    public double PeakBand = 14;
    public double AxisGap = 4;
    public double AxisBand = 14;
    public double Gap = 2;
    public double Radius = 4;
    public double MaxBarWidth = 36;
    public double LabelSize = 10;
    public double MinBar = 1.5;
}

/// <summary>One-hue column chart: crisp bars, a quiet peak line and a few axis labels.</summary>
public static class BarChart
{
    static readonly Pen BasePen = Ink.FrozenPen(Theme.White(0.16), 1);
    static readonly Pen PeakPen = Ink.FrozenPen(Theme.White(0.07), 1);

    public static Rect Plot(Rect area, BarChartStyle s) =>
        new Rect(area.Left, area.Top + s.PeakBand, area.Width, Math.Max(1, area.Height - s.PeakBand - s.AxisGap - s.AxisBand));

    static double Edge(Rect area, int n, int i) => Math.Round(area.Left + area.Width * i / n);

    /// <summary>The full-height column of slot i, including its gaps: the hit target.</summary>
    public static Rect Column(Rect area, int n, int i) =>
        new Rect(Edge(area, n, i), area.Top, Edge(area, n, i + 1) - Edge(area, n, i), area.Height);

    /// <summary>Index of the column under x, or -1.</summary>
    public static int ColumnAt(Rect area, int n, double x)
    {
        if (n <= 0 || x < area.Left || x >= area.Right) return -1;
        var i = (int)((x - area.Left) / area.Width * n);
        return Math.Max(0, Math.Min(n - 1, i));
    }

    public static Rect BarRect(Rect col, double bottom, double h, BarChartStyle s)
    {
        var w = Math.Max(1, Math.Min(col.Width - s.Gap, s.MaxBarWidth));
        var x = col.Left + (col.Width - w) / 2;
        return new Rect(x, bottom - h, w, h);
    }

    static string HourLabel(int h)
    {
        if (h == 0) return "12 AM";
        if (h < 12) return h.ToString(CultureInfo.InvariantCulture) + " AM";
        if (h == 12) return "12 PM";
        return (h - 12).ToString(CultureInfo.InvariantCulture) + " PM";
    }

    /// <summary>Candidate axis labels, left to right: every 6 hours, every day of a week, every 7th day of a month ending today.</summary>
    public static List<(int Index, string Text)> AxisLabels(IReadOnlyList<Slot> slots, Period period)
    {
        var list = new List<(int Index, string Text)>();
        var n = slots.Count;
        var prevHour = -1;
        for (var i = 0; i < n; i++)
        {
            var st = slots[i].Start;
            if (period == Period.Today)
            {
                if (st.Hour % 6 == 0 && st.Hour != prevHour)
                {
                    list.Add((i, HourLabel(st.Hour)));
                    prevHour = st.Hour;
                }
            }
            else if (period == Period.Week)
            {
                list.Add((i, st.ToString("ddd", CultureInfo.InvariantCulture)));
            }
            else if ((n - 1 - i) % 7 == 0)
            {
                list.Add((i, st.ToString("d MMM", CultureInfo.InvariantCulture)));
            }
        }
        return list;
    }

    /// <summary>Draws the chart. grow(i) is the 0..1 growth of bar i (null = full). hover = column index or -1.</summary>
    public static void Draw(DrawingContext dc, Rect area, IReadOnlyList<Slot> slots, Period period, DateTime now,
                            string symbol, BarChartStyle s, double dpi, Func<int, double>? grow, int hover)
    {
        var n = slots.Count;
        if (n == 0) return;
        var plot = Plot(area, s);
        double max = 0;
        for (var i = 0; i < n; i++) if (slots[i].Spent > max) max = slots[i].Spent;

        if (max > 0)
        {
            var y = Math.Round(plot.Top) + 0.5;
            dc.DrawLine(PeakPen, new Point(area.Left, y), new Point(area.Right, y));
            var label = Theme.Text("Peak " + Fmt.MoneyShort(max, symbol), s.LabelSize, FontWeights.Normal, Theme.White(0.55), dpi);
            dc.DrawText(label, new Point(area.Left, area.Top + (s.PeakBand - label.Height) / 2));
        }

        var baseY = Math.Round(plot.Bottom) + 0.5;
        for (var i = 0; i < n; i++)
        {
            var col = Column(area, n, i);
            var sl = slots[i];
            if (hover == i)
                dc.DrawRoundedRectangle(Theme.White(0.06), null, new Rect(col.Left, plot.Top, col.Width, plot.Height), 4, 4);

            var g = grow == null ? 1 : Math.Max(0, Math.Min(1, grow(i)));
            if (sl.Spent > 0 && max > 0)
            {
                var h = Math.Max(s.MinBar, sl.Spent / max * plot.Height) * g;
                if (h >= 0.25)
                {
                    var r = BarRect(col, plot.Bottom, h, s);
                    var brush = hover < 0 ? Theme.White(0.72) : (hover == i ? Theme.White(0.96) : Theme.White(0.40));
                    DrawTopRounded(dc, brush, r, s.Radius);
                }
            }
            else if (sl.Start > now)
            {
                var r = BarRect(col, plot.Bottom, 2, s);
                dc.DrawRectangle(Theme.White(0.08), null, r);
            }
        }
        dc.DrawLine(BasePen, new Point(area.Left, baseY), new Point(area.Right, baseY));

        var labels = AxisLabels(slots, period);
        var limit = double.MaxValue;
        for (var k = labels.Count - 1; k >= 0; k--)
        {
            var t = Theme.Text(labels[k].Text, s.LabelSize, FontWeights.Normal, Theme.White(0.55), dpi);
            var col = Column(area, n, labels[k].Index);
            var x = col.Left + col.Width / 2 - t.Width / 2;
            x = Math.Max(area.Left, Math.Min(x, Math.Max(area.Left, area.Right - t.Width)));
            if (x + t.Width + 6 > limit) continue;
            dc.DrawText(t, new Point(x, plot.Bottom + s.AxisGap));
            limit = x;
        }
    }

    /// <summary>A bar with rounded top corners and a square foot.</summary>
    public static void DrawTopRounded(DrawingContext dc, Brush brush, Rect r, double radius)
    {
        var rad = Math.Min(radius, Math.Min(r.Width / 2, r.Height));
        if (rad < 0.75)
        {
            dc.DrawRectangle(brush, null, r);
            return;
        }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(r.Left, r.Bottom), true, true);
            ctx.LineTo(new Point(r.Left, r.Top + rad), false, false);
            ctx.ArcTo(new Point(r.Left + rad, r.Top), new Size(rad, rad), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(r.Right - rad, r.Top), false, false);
            ctx.ArcTo(new Point(r.Right, r.Top + rad), new Size(rad, rad), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(r.Right, r.Bottom), false, false);
        }
        g.Freeze();
        dc.DrawGeometry(brush, null, g);
    }
}
