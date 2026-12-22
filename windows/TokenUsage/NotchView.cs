using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace TokenUsage;

/// <summary>Draws the edge notch, header, rings, hover card, peek and gear. The panels are separate elements on top.</summary>
public sealed class NotchView : FrameworkElement
{
    const double R1 = 0.36, D1 = 0.86;      // phase spring
    const double R2 = 0.26, D2 = 0.9;       // hover spring
    const double SweepStaggerMs = 30;

    sealed class RowAnim
    {
        public Spring Highlight = null!;
        public Spring Fraction = null!;
        public Spring Pulse = null!;
        public Spring Appear = null!;
        public Spring Spent = null!;
        public Spring Tokens = null!;
        public DateTime? LastActivity;
    }

    readonly AppModel model;
    readonly Animator anim;

    readonly Spring notchW, notchH, dotT, ringsT, gearT, gearY, gearRot, cardT, cardTop, cardBot, peekT, headerHot, totalSp;
    readonly Dictionary<string, RowAnim> rowAnims = new();
    UsageRow? cardRow;
    PeekInfo? lastPeek;
    AppModel.Phase prevPhase = AppModel.Phase.Collapsed;
    DispatcherTimer? sweepTimer;
    int sweepNext;
    List<RowAnim> sweepOrder = new();

    public NotchView(AppModel model, Animator anim)
    {
        this.model = model;
        this.anim = anim;
        Width = Layout.W;
        Height = Layout.H;
        notchW = anim.Make(Layout.TabW, R1, D1, 0.05);
        notchH = anim.Make(Layout.TabH, R1, D1, 0.05);
        dotT = anim.Make(1, R1, D1);
        ringsT = anim.Make(0, R1, D1);
        gearT = anim.Make(0, R1, D1);
        gearY = anim.Make(new Layout(0).GearCenter(0).Y, R1, D1, 0.05);
        gearRot = anim.Make(0, R1, D1, 0.05);
        cardT = anim.Make(0, R2, D2);
        cardTop = anim.Make(Layout.TabCY - Layout.CardH / 2, R2, D2, 0.05);
        cardBot = anim.Make(Layout.TabCY + Layout.CardH / 2, R2, D2, 0.05);
        peekT = anim.Make(0, R1, D1);
        headerHot = anim.Make(0, R2, D2);
        totalSp = anim.Make(0, R1, 1.0, 0.0005);
        anim.Frame += InvalidateVisual;
        Update();
    }

    RowAnim MakeRow(double frac, double spent, double tokens, double appear) => new()
    {
        Highlight = anim.Make(0, R2, D2),
        Fraction = anim.Make(frac, R1, D1, 0.0005),
        Pulse = anim.Make(1, 0.7, 1.0, 0.002),
        Appear = anim.Make(appear, R2, D2),
        Spent = anim.Make(spent, R1, 1.0, 0.0005),
        Tokens = anim.Make(tokens, R1, 1.0, 0.5),
    };

    void ForgetRow(RowAnim a)
    {
        anim.Forget(a.Highlight);
        anim.Forget(a.Fraction);
        anim.Forget(a.Pulse);
        anim.Forget(a.Appear);
        anim.Forget(a.Spent);
        anim.Forget(a.Tokens);
    }

    /// <summary>Points every spring at the model's current state. While collapsed it never touches the rows.</summary>
    public void Update()
    {
        var phase = model.CurrentPhase;
        var collapsed = phase == AppModel.Phase.Collapsed;
        var L = collapsed ? new Layout(0) : model.Layout;
        var opening = collapsed == false && prevPhase == AppModel.Phase.Collapsed;
        prevPhase = phase;

        anim.Set(notchW, collapsed ? Layout.TabW : phase == AppModel.Phase.Sidebar ? Layout.SidebarW : 0);
        anim.Set(notchH, collapsed ? Layout.TabH : L.SidebarH);
        anim.Set(dotT, collapsed ? 1 : 0);
        anim.Set(ringsT, phase == AppModel.Phase.Sidebar ? 1 : 0);
        anim.Set(gearT, collapsed ? 0 : 1);
        anim.Set(gearRot, phase == AppModel.Phase.Settings ? 90 : 0);
        var gy = L.GearCenter(model.PanelH).Y;
        if (gearT.Value < 0.01 && gearT.Target > 0) Animator.Snap(gearY, gy);
        else anim.Set(gearY, gy);

        // Peek: slides out of the tab while collapsed; the last text stays drawn while it slides back.
        if (model.Peek != null) lastPeek = model.Peek;
        anim.Set(peekT, collapsed && model.Peek != null ? 1 : 0);

        if (collapsed)
        {
            anim.Set(cardT, 0);
            anim.Set(headerHot, 0);
            InvalidateVisual();
            return;
        }

        var rows = model.Rows;
        var insights = model.CurrentInsights;
        anim.Set(totalSp, model.Total);
        anim.Set(headerHot, model.HeaderHot ? 1 : 0);

        // Card: follows the hovered/pinned row; keeps drawing the last row while it fades out.
        var shown = phase == AppModel.Phase.Sidebar ? model.ShownIndex : null;
        if (shown is int i && i < rows.Count)
        {
            var cr = L.CardRect(i);
            if (cardT.Value < 0.02)
            {
                Animator.Snap(cardTop, cr.Top);
                Animator.Snap(cardBot, cr.Bottom);
            }
            else
            {
                anim.Set(cardTop, cr.Top);
                anim.Set(cardBot, cr.Bottom);
            }
            cardRow = rows[i];
            anim.Set(cardT, 1);
        }
        else
        {
            anim.Set(cardT, 0);
            if (cardRow != null) cardRow = rows.FirstOrDefault(r => r.Id == cardRow.Id) ?? cardRow;
        }

        // Rows.
        var ids = new HashSet<string>();
        var order = new List<RowAnim>();
        foreach (var row in rows)
        {
            ids.Add(row.Id);
            var frac = Math.Max(0.001, Math.Min(row.Fraction, 1));
            var tokens = row.Usage.Total.Total;
            if (!rowAnims.TryGetValue(row.Id, out var a))
            {
                a = MakeRow(opening ? 0.001 : frac, opening ? 0 : row.Spent, opening ? 0 : tokens, opening ? 0 : 1);
                rowAnims[row.Id] = a;
            }
            else if (opening)
            {
                Animator.Snap(a.Highlight, 0);
                Animator.Snap(a.Fraction, 0.001);
                Animator.Snap(a.Spent, 0);
                Animator.Snap(a.Tokens, 0);
                Animator.Snap(a.Appear, 0);
            }
            order.Add(a);
            anim.Set(a.Highlight, model.ShownModel == row.Id ? 1 : 0);
            anim.Set(a.Fraction, frac);
            anim.Set(a.Spent, row.Spent);
            anim.Set(a.Tokens, tokens);

            // One pulse when new tokens land, never on the first look.
            var act = insights.LastActivity.TryGetValue(row.Id, out var t) ? t : (DateTime?)null;
            if (a.LastActivity != null && act != null && act > a.LastActivity && !opening)
            {
                Animator.Snap(a.Pulse, 0);
                anim.Set(a.Pulse, 1);
            }
            a.LastActivity = act;
            if (!opening) anim.Set(a.Appear, 1);
        }
        foreach (var gone in rowAnims.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            ForgetRow(rowAnims[gone]);
            rowAnims.Remove(gone);
        }

        if (opening) StartSweep(order);
        InvalidateVisual();
    }

    /// <summary>Rows appear one after another, about 30 ms apart. The timer exists only while the sweep runs.</summary>
    void StartSweep(List<RowAnim> order)
    {
        sweepTimer?.Stop();
        sweepTimer = null;
        if (anim.Instant || order.Count == 0)
        {
            foreach (var a in order) anim.Set(a.Appear, 1);
            return;
        }
        sweepOrder = order;
        sweepNext = 0;
        SweepStep();
        if (sweepNext < sweepOrder.Count)
        {
            sweepTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(SweepStaggerMs) };
            sweepTimer.Tick += (_, _) =>
            {
                SweepStep();
                if (sweepNext >= sweepOrder.Count)
                {
                    sweepTimer?.Stop();
                    sweepTimer = null;
                }
            };
            sweepTimer.Start();
        }
    }

    void SweepStep()
    {
        if (sweepNext >= sweepOrder.Count) return;
        anim.Set(sweepOrder[sweepNext++].Appear, 1);
    }

    double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    protected override void OnRender(DrawingContext dc)
    {
        var needLayout = ringsT.Value > 0.005 || gearT.Value > 0.005 || cardT.Value > 0.005;
        var L = needLayout ? model.Layout : new Layout(0);
        var sidebar = L.SidebarRect;

        if (cardT.Value > 0.005 && cardRow != null) DrawCard(dc, cardRow, sidebar);

        DrawNotch(dc, notchW.Value, notchH.Value);

        if (dotT.Value > 0.005)
        {
            var c = new Point(Layout.W - Layout.TabW / 2 + 1, Layout.TabCY);
            var s = 0.2 + 0.8 * dotT.Value;
            dc.PushOpacity(Math.Clamp(dotT.Value, 0, 1));
            dc.DrawEllipse(Brushes.White, null, c, 2.5 * s, 2.5 * s);
            dc.Pop();
        }

        if (peekT.Value > 0.005 && lastPeek != null) DrawPeek(dc, lastPeek);

        if (ringsT.Value > 0.005) DrawRings(dc, L);

        if (gearT.Value > 0.005) DrawGear(dc);
    }

    static void DrawNotch(DrawingContext dc, double w, double h)
    {
        if (w > 0.5 && h > 0.5) dc.DrawGeometry(Theme.Panel, null, NotchGeometry(w, h));
    }

    static StreamGeometry NotchGeometry(double w, double h)
    {
        const double right = Layout.W;
        var left = right - w;
        var top = Layout.TabCY - h / 2;
        var bottom = Layout.TabCY + h / 2;
        var f = Math.Min(12, Math.Min(w * 0.45, h * 0.2));
        var r = Math.Max(0, Math.Min(24, Math.Min(w - f, h / 2)));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(right, top - f), true, true);
            ctx.QuadraticBezierTo(new Point(right, top), new Point(right - f, top), true, false);
            ctx.LineTo(new Point(left + r, top), true, false);
            ctx.ArcTo(new Point(left, top + r), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, false);
            ctx.LineTo(new Point(left, bottom - r), true, false);
            ctx.ArcTo(new Point(left + r, bottom), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, false);
            ctx.LineTo(new Point(right - f, bottom), true, false);
            ctx.QuadraticBezierTo(new Point(right, bottom), new Point(right, bottom + f), true, false);
        }
        g.Freeze();
        return g;
    }

    void DrawPeek(DrawingContext dc, PeekInfo info)
    {
        var t = Math.Clamp(peekT.Value, 0, 1);
        var home = new Layout(0).PeekRect;
        var rect = new Rect(home.X + (1 - peekT.Value) * (home.Width + Layout.TabW + 8), home.Y, home.Width, home.Height);
        dc.PushOpacity(Math.Clamp(t * 1.5, 0, 1));
        dc.DrawRoundedRectangle(Theme.Panel, new Pen(Theme.White(0.08), 1), rect, 20, 20);

        var dpi = Dpi;
        var color = Theme.PaletteColor(info.ColorIndex);
        var c = new Point(rect.Left + 30, rect.Top + rect.Height / 2);
        dc.DrawEllipse(Theme.Brush(color, 0.25), null, c, 17, 17);
        Icons.Draw(dc, info.Icon, c, 16, Brushes.White, 1.1);

        var left = rect.Left + 54;
        var w = rect.Right - 14 - left;
        var title = Theme.Text(info.Title, 12, FontWeights.SemiBold, Brushes.White, dpi, w);
        var detail = Theme.Text(info.Detail, 10.5, FontWeights.Normal, Theme.Dim, dpi, w);
        var total = title.Height + detail.Height + 1;
        var y = rect.Top + (rect.Height - total) / 2;
        dc.DrawText(title, new Point(left, y));
        dc.DrawText(detail, new Point(left, y + title.Height + 1));
        dc.Pop();
    }

    void DrawHeader(DrawingContext dc, Layout L, double dpi)
    {
        var r = L.HeaderRect;
        if (headerHot.Value > 0.01)
            dc.DrawRoundedRectangle(Theme.White(0.1 * headerHot.Value), null, r, 14, 14);
        var total = Theme.Text(Fmt.MoneyShort(totalSp.Value, model.Settings.Symbol), 13, FontWeights.Bold, Brushes.White, dpi);
        FitWidth(total, 13, r.Width - 6);
        var label = Theme.Text(model.Settings.Period.Title(), 9, FontWeights.Medium, Theme.Dim, dpi, r.Width - 4, TextAlignment.Center);
        var h = total.Height + label.Height - 1;
        var y = r.Top + (r.Height - h) / 2;
        dc.DrawText(total, new Point(r.Left + (r.Width - total.WidthIncludingTrailingWhitespace) / 2, y));
        dc.DrawText(label, new Point(r.Left + 2, y + total.Height - 1));
    }

    void DrawRings(DrawingContext dc, Layout L)
    {
        if (notchW.Value <= 0.5 || notchH.Value <= 0.5) return;
        dc.PushClip(NotchGeometry(notchW.Value, notchH.Value)); // nothing shows outside the notch while it grows
        var t = Math.Clamp(ringsT.Value, 0, 1);
        var sidebar = L.SidebarRect;
        var s = 0.8 + 0.2 * ringsT.Value;
        dc.PushTransform(new ScaleTransform(s, s, Layout.W, sidebar.Top + sidebar.Height / 2));
        dc.PushOpacity(t);

        var settings = model.Settings;
        var dpi = Dpi;
        DrawHeader(dc, L, dpi);

        var rows = model.Rows;
        if (rows.Count == 0)
        {
            var slot = L.RowRect(0);
            var c = new Point(slot.Left + slot.Width / 2, slot.Top + slot.Height / 2);
            Icons.Draw(dc, "tray", new Point(c.X, c.Y - 9), 17, Theme.Dim);
            var label = Theme.Text(model.Scanning ? "Reading" : "No usage", 10, FontWeights.Medium, Theme.Dim, dpi);
            dc.DrawText(label, new Point(c.X - label.Width / 2, c.Y + 5));
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (!rowAnims.TryGetValue(row.Id, out var a)) continue;
            var ap = Math.Clamp(a.Appear.Value, 0, 1.2);
            var r = L.RowRect(i);
            var rc = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
            var k = 0.7 + 0.3 * ap;
            dc.PushTransform(new ScaleTransform(k, k, rc.X, rc.Y));
            dc.PushOpacity(Math.Clamp(ap, 0, 1));
            DrawRing(dc, row, a, r, model.Pinned == row.Id, model.IsLive(row.Id), settings.RingDisplay, settings.Symbol, dpi);
            dc.Pop();
            dc.Pop();
        }
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    static void DrawRing(DrawingContext dc, UsageRow row, RowAnim a, Rect r, bool pinned, bool live,
                         RingDisplay display, string symbol, double dpi)
    {
        var hl = a.Highlight.Value;
        var frac = a.Fraction.Value;
        var color = Theme.PaletteColor(row.ColorIndex);
        var over = row.Fraction > 1;
        var labelBrush = over ? Theme.Red : Theme.White(0.85);
        var shownFraction = row.Budget > 0 ? a.Spent.Value / row.Budget : row.Fraction;

        FormattedText line1, line2 = null!;
        var hasLine2 = false;
        switch (display)
        {
            case RingDisplay.MoneyAndPercent:
                line1 = Theme.Text(Fmt.MoneyShort(a.Spent.Value, symbol), 11, FontWeights.SemiBold, labelBrush, dpi);
                line2 = Theme.Text(Fmt.Percent(shownFraction), 9, FontWeights.Medium,
                                   over ? Theme.Brush(Theme.Rgb(1, 0.45, 0.45), 0.6) : Theme.White(0.51), dpi);
                hasLine2 = true;
                break;
            case RingDisplay.Tokens:
                line1 = Theme.Text(Fmt.Tokens(a.Tokens.Value), 12, FontWeights.SemiBold, labelBrush, dpi);
                break;
            default:
                line1 = Theme.Text(Fmt.Percent(shownFraction), 12, FontWeights.SemiBold, labelBrush, dpi);
                break;
        }
        FitWidth(line1, display == RingDisplay.MoneyAndPercent ? 11 : 12, r.Width - 6);
        if (hasLine2) FitWidth(line2, 9, r.Width - 6);
        var labelH = line1.Height + (hasLine2 ? line2.Height : 0);
        var contentH = 44 + 5 + labelH;
        var top = r.Top + (r.Height - contentH) / 2;
        var c = new Point(r.Left + r.Width / 2, top + 22);

        var scale = 1 + 0.07 * hl;
        dc.PushTransform(new ScaleTransform(scale, scale, c.X, c.Y));
        const double radius = 20; // 44pt frame, 4pt stroke centered on the circle
        dc.DrawEllipse(null, new Pen(Theme.White(0.1), 4), c, radius, radius);
        var arc = Arc(c, radius, frac);
        if (hl > 0.01)
        {
            // Soft glow: a few wide, faint strokes instead of a blur pass.
            foreach (var (w, al) in new[] { (12.0, 0.10), (9.0, 0.14), (6.5, 0.2) })
            {
                var pen = new Pen(Theme.Brush(color, al * hl * 1.3), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawGeometry(null, pen, arc);
            }
        }
        dc.DrawGeometry(null, new Pen(Theme.Brush(color), 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, arc);
        Icons.Draw(dc, row.Icon, c, 16, Brushes.White, 1.1);
        if (pinned) dc.DrawEllipse(Theme.Brush(color), null, new Point(c.X - 17, c.Y - 17), 3.5, 3.5);

        if (live)
        {
            var dot = new Point(c.X + 17, c.Y - 17);
            var green = Theme.Rgb(0.35, 0.85, 0.5);
            var p = a.Pulse.Value;
            if (p > 0.001 && p < 0.999)
                dc.DrawEllipse(null, new Pen(Theme.Brush(green, 0.7 * (1 - p)), 1.5), dot, 3 + 9 * p, 3 + 9 * p);
            dc.DrawEllipse(Theme.Brush(green), null, dot, 3, 3);
        }
        dc.Pop();

        var y = top + 44 + 5;
        dc.DrawText(line1, new Point(c.X - line1.WidthIncludingTrailingWhitespace / 2, y));
        if (hasLine2) dc.DrawText(line2, new Point(c.X - line2.WidthIncludingTrailingWhitespace / 2, y + line1.Height - 1));
    }

    /// <summary>Shrinks a label to fit, down to 70% of its size.</summary>
    static void FitWidth(FormattedText t, double size, double max)
    {
        if (t.Width <= max) return;
        t.SetFontSize(size * Math.Max(0.7, max / t.Width));
    }

    static Geometry Arc(Point c, double r, double frac)
    {
        frac = Math.Clamp(frac, 0.001, 0.9999);
        var a0 = -Math.PI / 2;
        var a1 = a0 + frac * 2 * Math.PI;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0)), false, false);
            ctx.ArcTo(new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1)), new Size(r, r), 0,
                      frac > 0.5, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    string? ForecastText(string id)
    {
        var ins = model.CurrentInsights;
        if (ins.Forecast is not Forecast f) return null;
        if (!ins.ForecastByModel.TryGetValue(id, out var v) || v <= 0) return null;
        var money = Fmt.Money(v, model.Settings.Symbol);
        return f.Kind switch
        {
            ForecastKind.EndOfDay => "On pace for " + money + " today",
            ForecastKind.Per30Days => "\u2248 " + money + " / 30 days",
            _ => "\u2248 " + money + " / day",
        };
    }

    void DrawCard(DrawingContext dc, UsageRow row, Rect bar)
    {
        var sidebarLeft = bar.Left;
        var t = Math.Clamp(cardT.Value, 0, 1);
        var rect = new Rect(sidebarLeft - Layout.CardW + Layout.CardOverlap, cardTop.Value, Layout.CardW, Math.Max(40, cardBot.Value - cardTop.Value));
        var s = 0.55 + 0.45 * cardT.Value;
        dc.PushTransform(new ScaleTransform(s, s, rect.Right, rect.Top + rect.Height / 2));
        dc.PushOpacity(t);

        // Concave fillets where the card meets the sidebar.
        const double f = 14;
        // Where the card meets the sidebar's end, fill the rounded corner square so the edge is one straight line.
        const double corner = 24;
        if (rect.Top - bar.Top < 0.5) dc.DrawRectangle(Theme.Panel, null, new Rect(sidebarLeft, rect.Top, corner, corner));
        else dc.DrawGeometry(Theme.Panel, null, Fillet(new Rect(sidebarLeft - f + 0.5, rect.Top - f + 0.5, f, f), true));
        if (bar.Bottom - rect.Bottom < 0.5) dc.DrawRectangle(Theme.Panel, null, new Rect(sidebarLeft, rect.Bottom - corner, corner, corner));
        else dc.DrawGeometry(Theme.Panel, null, Fillet(new Rect(sidebarLeft - f + 0.5, rect.Bottom - 0.5, f, f), false));
        dc.DrawRoundedRectangle(Theme.Panel, null, rect, 22, 22);

        var dpi = Dpi;
        var color = Theme.PaletteColor(row.ColorIndex);
        var pinned = model.Pinned == row.Id;
        var left = rect.Left + 18;
        var right = rect.Right - (Layout.CardOverlap + 10);
        var top = rect.Top + 13;
        var symbol = model.Settings.Symbol;

        var name = Theme.Text(row.Name, 13, FontWeights.Medium, Theme.White(0.92), dpi, right - left - 26);
        dc.DrawText(name, new Point(left, top));
        var pin = Theme.Glyph(pinned ? Theme.PinnedGlyph : Theme.PinGlyph, 11, pinned ? Theme.Brush(color) : Theme.White(0.4), dpi);
        dc.DrawText(pin, new Point(right - 10 - pin.Width / 2, top + name.Height / 2 - pin.Height / 2));

        var spent = Theme.Text(Fmt.Money(row.Spent, symbol), 22, FontWeights.SemiBold, Brushes.White, dpi);
        var leftV = Theme.Text(Fmt.Money(Math.Abs(row.Left), symbol), 22, FontWeights.Normal, Theme.White(0.8), dpi);
        var avail = right - left;
        var need = spent.Width + 16 + leftV.Width;
        if (need > avail)
        {
            var k = Math.Max(0.6, avail / need);
            spent.SetFontSize(22 * k);
            leftV.SetFontSize(22 * k);
        }
        var vy = top + name.Height + 4;
        dc.DrawText(spent, new Point(left, vy));
        var x2 = left + spent.Width + 16;
        dc.DrawText(leftV, new Point(x2, vy + (spent.Baseline - leftV.Baseline)));
        var ly = vy + spent.Height - 3;
        dc.DrawText(Theme.Text("Spent", 11, FontWeights.Normal, Theme.Dim, dpi), new Point(left, ly));
        var over = row.Left < 0;
        dc.DrawText(Theme.Text(over ? "Over" : "Left", 11, FontWeights.Normal, over ? Theme.Red : Theme.Dim, dpi), new Point(x2, ly));

        // Mini bars and one forecast line; both are skipped when there is no history to show.
        var ins = model.CurrentInsights;
        if (ins.HasHistory)
        {
            var hist = ins.History(row.Id);
            var barsTop = ly + 20;
            var barsH = 20.0;
            if (hist.Length > 0 && hist.Max() > 0)
            {
                var max = hist.Max();
                var gap = 2.0;
                var bw = Math.Max(1.5, (avail - gap * (hist.Length - 1)) / hist.Length);
                for (var i = 0; i < hist.Length; i++)
                {
                    var h = Math.Max(1.5, barsH * hist[i] / max);
                    var x = left + i * (bw + gap);
                    if (x + bw > right + 0.5) break;
                    dc.DrawRoundedRectangle(Theme.Brush(color, hist[i] > 0 ? 0.85 : 0.25), null,
                                            new Rect(x, barsTop + barsH - h, bw, h), 1, 1);
                }
            }
            var fc = ForecastText(row.Id);
            if (fc != null)
                dc.DrawText(Theme.Text(fc, 10.5, FontWeights.Normal, Theme.White(0.6), dpi, avail), new Point(left, barsTop + barsH + 4));
        }

        dc.Pop();
        dc.Pop();
    }

    /// <summary>bottom: filled corner at the bottom-right (above the card); otherwise at the top-right (below it).</summary>
    static Geometry Fillet(Rect r, bool bottom)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            if (bottom)
            {
                ctx.BeginFigure(new Point(r.Right, r.Top), true, true);
                ctx.LineTo(new Point(r.Right, r.Bottom), false, false);
                ctx.LineTo(new Point(r.Left, r.Bottom), false, false);
                ctx.QuadraticBezierTo(new Point(r.Right, r.Bottom), new Point(r.Right, r.Top), false, false);
            }
            else
            {
                ctx.BeginFigure(new Point(r.Right, r.Bottom), true, true);
                ctx.LineTo(new Point(r.Right, r.Top), false, false);
                ctx.LineTo(new Point(r.Left, r.Top), false, false);
                ctx.QuadraticBezierTo(new Point(r.Right, r.Top), new Point(r.Right, r.Bottom), false, false);
            }
        }
        g.Freeze();
        return g;
    }

    void DrawGear(DrawingContext dc)
    {
        var t = Math.Clamp(gearT.Value, 0, 1);
        var c = new Point(Layout.W - Layout.SidebarW / 2, gearY.Value);
        var s = 0.3 + 0.7 * gearT.Value;
        dc.PushTransform(new ScaleTransform(s, s, c.X, c.Y));
        dc.PushOpacity(t);
        const double r = Layout.GearD / 2;
        dc.DrawEllipse(Theme.Panel, null, c, r, r);
        dc.DrawEllipse(null, new Pen(Theme.White(0.08), 1), c, r - 0.5, r - 0.5);
        var glyph = Theme.Glyph(Theme.GearGlyph, 17, Brushes.White, Dpi);
        dc.PushTransform(new RotateTransform(gearRot.Value, c.X, c.Y));
        dc.DrawText(glyph, new Point(c.X - glyph.Width / 2, c.Y - glyph.Height / 2));
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }
}
