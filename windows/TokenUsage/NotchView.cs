using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace TokenUsage;

/// <summary>Draws the edge notch, rings, hover card and gear. The settings panel is a separate element on top.</summary>
public sealed class NotchView : FrameworkElement
{
    const double R1 = 0.36, D1 = 0.86;      // phase spring
    const double R2 = 0.26, D2 = 0.9;       // hover spring

    readonly AppModel model;
    readonly Animator anim;

    readonly Spring notchW, notchH, dotT, ringsT, gearT, gearY, gearRot, cardT, cardY;
    readonly Dictionary<string, (Spring Highlight, Spring Fraction)> rowSprings = new();
    UsageRow? cardRow;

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
        gearY = anim.Make(model.Layout.GearCenter(false).Y, R1, D1, 0.05);
        gearRot = anim.Make(0, R1, D1, 0.05);
        cardT = anim.Make(0, R2, D2);
        cardY = anim.Make(Layout.TabCY, R2, D2, 0.05);
        anim.Frame += InvalidateVisual;
        Update();
    }

    /// <summary>Points every spring at the model's current state.</summary>
    public void Update()
    {
        var L = model.Layout;
        var phase = model.CurrentPhase;
        anim.Set(notchW, phase == AppModel.Phase.Sidebar ? Layout.SidebarW : phase == AppModel.Phase.Collapsed ? Layout.TabW : 0);
        anim.Set(notchH, phase == AppModel.Phase.Sidebar ? L.SidebarH : Layout.TabH);
        anim.Set(dotT, phase == AppModel.Phase.Collapsed ? 1 : 0);
        anim.Set(ringsT, phase == AppModel.Phase.Sidebar ? 1 : 0);
        anim.Set(gearT, phase == AppModel.Phase.Collapsed ? 0 : 1);
        var settings = phase == AppModel.Phase.Settings;
        anim.Set(gearRot, settings ? 90 : 0);
        var gy = L.GearCenter(settings).Y;
        if (gearT.Value < 0.01 && gearT.Target > 0) Animator.Snap(gearY, gy);
        else anim.Set(gearY, gy);

        // Card: follows the hovered/pinned row; keeps drawing the last row while it fades out.
        var shown = phase == AppModel.Phase.Sidebar ? model.ShownIndex : null;
        if (shown is int i && i < Layout.MaxRows)
        {
            var row = model.Rows[i];
            var y = L.CardRect(i).Top + Layout.CardH / 2;
            if (cardT.Value < 0.02) Animator.Snap(cardY, y);
            else anim.Set(cardY, y);
            cardRow = row;
            anim.Set(cardT, 1);
        }
        else
        {
            anim.Set(cardT, 0);
            if (cardRow != null) cardRow = model.Rows.FirstOrDefault(r => r.Id == cardRow.Id) ?? cardRow;
        }

        // Rings.
        var ids = new HashSet<string>();
        foreach (var row in model.Rows.Take(Layout.MaxRows))
        {
            ids.Add(row.Id);
            var frac = Math.Max(0.001, Math.Min(row.Fraction, 1));
            if (!rowSprings.TryGetValue(row.Id, out var s))
            {
                s = (anim.Make(0, R2, D2), anim.Make(frac, R1, D1, 0.0005));
                rowSprings[row.Id] = s;
            }
            anim.Set(s.Highlight, model.ShownModel == row.Id ? 1 : 0);
            anim.Set(s.Fraction, frac);
        }
        foreach (var gone in rowSprings.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            anim.Forget(rowSprings[gone].Highlight);
            anim.Forget(rowSprings[gone].Fraction);
            rowSprings.Remove(gone);
        }
        InvalidateVisual();
    }

    double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    protected override void OnRender(DrawingContext dc)
    {
        var L = model.Layout;
        var sidebar = L.SidebarRect;

        if (cardT.Value > 0.005 && cardRow != null) DrawCard(dc, cardRow, sidebar.Left);

        DrawNotch(dc, notchW.Value, notchH.Value);

        if (dotT.Value > 0.005)
        {
            var c = new Point(Layout.W - Layout.TabW / 2 + 1, Layout.TabCY);
            var s = 0.2 + 0.8 * dotT.Value;
            dc.PushOpacity(Math.Clamp(dotT.Value, 0, 1));
            dc.DrawEllipse(Brushes.White, null, c, 2.5 * s, 2.5 * s);
            dc.Pop();
        }

        if (ringsT.Value > 0.005) DrawRings(dc, L);

        if (gearT.Value > 0.005) DrawGear(dc);
    }

    static void DrawNotch(DrawingContext dc, double w, double h)
    {
        if (w <= 0.5 || h <= 0.5) return;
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
        dc.DrawGeometry(Theme.Panel, null, g);
    }

    void DrawRings(DrawingContext dc, Layout L)
    {
        var t = Math.Clamp(ringsT.Value, 0, 1);
        var sidebar = L.SidebarRect;
        var s = 0.8 + 0.2 * ringsT.Value;
        dc.PushTransform(new ScaleTransform(s, s, Layout.W, sidebar.Top + sidebar.Height / 2));
        dc.PushOpacity(t);

        var settings = model.Settings;
        var dpi = Dpi;
        if (model.Rows.Count == 0)
        {
            var c = new Point(sidebar.Left + sidebar.Width / 2, sidebar.Top + sidebar.Height / 2);
            Icons.Draw(dc, "tray", new Point(c.X, c.Y - 9), 17, Theme.Dim);
            var label = Theme.Text(model.Scanning ? "Reading" : "No usage", 10, FontWeights.Medium, Theme.Dim, dpi);
            dc.DrawText(label, new Point(c.X - label.Width / 2, c.Y + 5));
        }

        var rows = model.Rows.Take(Layout.MaxRows).ToList();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (!rowSprings.TryGetValue(row.Id, out var sp)) continue;
            DrawRing(dc, row, L.RowRect(i), sp.Highlight.Value, sp.Fraction.Value,
                     model.Pinned == row.Id, settings.RingDisplay, settings.Symbol, dpi);
        }
        dc.Pop();
        dc.Pop();
    }

    static void DrawRing(DrawingContext dc, UsageRow row, Rect r, double hl, double frac, bool pinned,
                         RingDisplay display, string symbol, double dpi)
    {
        var color = Theme.PaletteColor(row.ColorIndex);
        var over = row.Fraction > 1;
        var labelBrush = over ? Theme.Red : Theme.White(0.85);

        FormattedText? line1, line2 = null;
        switch (display)
        {
            case RingDisplay.MoneyAndPercent:
                line1 = Theme.Text(Fmt.MoneyShort(row.Spent, symbol), 11, FontWeights.SemiBold, labelBrush, dpi);
                line2 = Theme.Text(Fmt.Percent(row.Fraction), 9, FontWeights.Medium,
                                   over ? Theme.Brush(Theme.Rgb(1, 0.45, 0.45), 0.6) : Theme.White(0.51), dpi);
                break;
            case RingDisplay.Tokens:
                line1 = Theme.Text(Fmt.Tokens(row.Usage.Total.Total), 12, FontWeights.SemiBold, labelBrush, dpi);
                break;
            default:
                line1 = Theme.Text(Fmt.Percent(row.Fraction), 12, FontWeights.SemiBold, labelBrush, dpi);
                break;
        }
        FitWidth(line1, display == RingDisplay.MoneyAndPercent ? 11 : 12, r.Width - 6);
        if (line2 != null) FitWidth(line2, 9, r.Width - 6);
        var labelH = line1.Height + (line2?.Height ?? 0);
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
            foreach (var (w, a) in new[] { (12.0, 0.10), (9.0, 0.14), (6.5, 0.2) })
            {
                var pen = new Pen(Theme.Brush(color, a * hl * 1.3), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawGeometry(null, pen, arc);
            }
        }
        dc.DrawGeometry(null, new Pen(Theme.Brush(color), 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, arc);
        Icons.Draw(dc, row.Icon, c, 16, Brushes.White, 1.1);
        if (pinned) dc.DrawEllipse(Theme.Brush(color), null, new Point(c.X + 17, c.Y - 17), 3.5, 3.5);
        dc.Pop();

        var y = top + 44 + 5;
        dc.DrawText(line1, new Point(c.X - line1.WidthIncludingTrailingWhitespace / 2, y));
        if (line2 != null) dc.DrawText(line2, new Point(c.X - line2.WidthIncludingTrailingWhitespace / 2, y + line1.Height - 1));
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

    void DrawCard(DrawingContext dc, UsageRow row, double sidebarLeft)
    {
        var t = Math.Clamp(cardT.Value, 0, 1);
        var rect = new Rect(sidebarLeft - Layout.CardW + Layout.CardOverlap, cardY.Value - Layout.CardH / 2, Layout.CardW, Layout.CardH);
        var s = 0.55 + 0.45 * cardT.Value;
        dc.PushTransform(new ScaleTransform(s, s, rect.Right, rect.Top + rect.Height / 2));
        dc.PushOpacity(t);

        // Concave fillets where the card meets the sidebar.
        const double f = 14;
        dc.DrawGeometry(Theme.Panel, null, Fillet(new Rect(sidebarLeft - f + 0.5, rect.Top - f + 0.5, f, f), true));
        dc.DrawGeometry(Theme.Panel, null, Fillet(new Rect(sidebarLeft - f + 0.5, rect.Bottom - 0.5, f, f), false));
        dc.DrawRoundedRectangle(Theme.Panel, null, rect, 22, 22);

        var dpi = Dpi;
        var color = Theme.PaletteColor(row.ColorIndex);
        var pinned = model.Pinned == row.Id;
        var left = rect.Left + 18;
        var right = rect.Right - (Layout.CardOverlap + 10);
        var top = rect.Top + 13;

        var name = Theme.Text(row.Name, 13, FontWeights.Medium, Theme.White(0.92), dpi, right - left - 26);
        dc.DrawText(name, new Point(left, top));
        var pin = Theme.Glyph(pinned ? Theme.PinnedGlyph : Theme.PinGlyph, 11, pinned ? Theme.Brush(color) : Theme.White(0.4), dpi);
        dc.DrawText(pin, new Point(right - 10 - pin.Width / 2, top + name.Height / 2 - pin.Height / 2));

        var spent = Theme.Text(Fmt.Money(row.Spent, model.Settings.Symbol), 22, FontWeights.SemiBold, Brushes.White, dpi);
        var leftV = Theme.Text(Fmt.Money(Math.Abs(row.Left), model.Settings.Symbol), 22, FontWeights.Normal, Theme.White(0.8), dpi);
        var avail = right - left;
        var need = spent.Width + 16 + leftV.Width;
        if (need > avail)
        {
            var k = Math.Max(0.6, avail / need);
            spent.SetFontSize(22 * k);
            leftV.SetFontSize(22 * k);
        }
        var vy = top + name.Height + 6;
        dc.DrawText(spent, new Point(left, vy));
        var x2 = left + spent.Width + 16;
        dc.DrawText(leftV, new Point(x2, vy + (spent.Baseline - leftV.Baseline)));
        var ly = vy + spent.Height - 2;
        dc.DrawText(Theme.Text("Spent", 11, FontWeights.Normal, Theme.Dim, dpi), new Point(left, ly));
        var over = row.Left < 0;
        dc.DrawText(Theme.Text(over ? "Over" : "Left", 11, FontWeights.Normal, over ? Theme.Red : Theme.Dim, dpi), new Point(x2, ly));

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
