using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TokenUsage;

/// <summary>The Insights panel. The host sizes and places it, fades it, and calls Update when data changes.</summary>
public sealed class InsightsPanel : FrameworkElement
{
    public const double PanelW = 372;
    public const double PanelH = 632;

    /// <summary>Layout constants, in device-independent pixels. The layout preview script reads these.</summary>
    static class Ix
    {
        public const double Pad = 20;
        public const double CloseSize = 22;
        public const double CloseTop = 16;
        public const double TitleSize = 15;
        public const double PillsTop = 48;
        public const double PillsH = 30;
        public const double PillInset = 2;
        public const double TotalTop = 88;
        public const double TotalH = 42;
        public const double TotalSize = 32;
        public const double TotalMin = 22;
        public const double RightColW = 150;
        public const double ChartTop = 156;
        public const double ChartH = 98;
        public const double NoChartH = 44;
        public const double SectionGap = 12;
        public const double StatsH = 56;
        public const double StatGap = 8;
        public const double FooterLine = 580;
        public const double BtnTop = 588;
        public const double BtnH = 26;
        public const double BtnW = 96;
        public const double ListHeadH = 24;
        public const double RowH = 26;
        public const double BlockGap = 10;
        public const double FadeH = 14;
        public const double TipW = 158;
        public const double NameL = 44;
        public const double ModelNameR = 164;
        public const double ModelBarL = 172;
        public const double ModelBarW = 54;
        public const double SpendR = 292;
        public const double PctR = 352;
        public const double ProjNameR = 146;
        public const double ProjReqR = 204;
        public const double ProjBarL = 212;
        public const double ProjBarW = 70;
    }

    enum Body { Empty, Scanning, Manual, Full }

    enum CopyState { Idle, Copied, Failed }

    // Hit ids: 0 close, 1..3 period pills, 4 copy.
    const int HitClose = 0, HitPill0 = 1, HitCopy = 4, HitCount = 5;

    sealed class Item
    {
        public int Kind; // 0 section title, 1 model, 2 project
        public string Title = "";
        public UsageRow? Row;
        public ProjectUsage? Project;
        public double Y;
        public double H;
    }

    readonly struct Geo
    {
        public readonly double ChartTop;
        public readonly double ChartBottom;
        public readonly double StatsTop;
        public readonly double ListTop;
        public readonly double ListBottom;

        public Geo(bool chart)
        {
            ChartTop = Ix.ChartTop;
            ChartBottom = ChartTop + (chart ? Ix.ChartH : Ix.NoChartH);
            StatsTop = ChartBottom + Ix.SectionGap;
            ListTop = StatsTop + Ix.StatsH + Ix.SectionGap;
            ListBottom = Ix.FooterLine - 4;
        }

        public double ListH => ListBottom - ListTop;
    }

    static readonly Pen BorderPen = Ink.FrozenPen(Theme.White(0.06), 1);
    static readonly Pen RulePen = Ink.FrozenPen(Theme.White(0.08), 1);
    static readonly Pen TipPen = Ink.FrozenPen(Theme.White(0.14), 1);
    static readonly Brush TipFill = FrozenBrush(Theme.Rgb(0.12, 0.12, 0.13));
    static readonly Brush FadeTop = FadeBrush(true);
    static readonly Brush FadeBottom = FadeBrush(false);
    static readonly BarChartStyle ChartStyle = new();

    static Brush FrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    static Brush FadeBrush(bool top)
    {
        var solid = Color.FromArgb(255, 0, 0, 0);
        var clear = Color.FromArgb(0, 0, 0, 0);
        var b = top ? new LinearGradientBrush(solid, clear, 90) : new LinearGradientBrush(clear, solid, 90);
        b.Freeze();
        return b;
    }

    public event Action<Period>? PeriodPicked;
    public event Action? CloseRequested;

    readonly Animator anim;
    readonly Spring intro, countP, scrollS;
    readonly Spring[] hv = new Spring[HitCount];

    Insights data = new();
    List<UsageRow> rows = new();
    Dictionary<string, UsageRow> byId = new();
    string symbol = "$";
    DataMode mode = DataMode.Live;
    bool scanning;
    DateTime now = DateTime.Now;
    Period selected = Period.Today;
    Period lastPeriod = Period.Today;
    bool hasPeriod;
    bool animate = true;
    bool subscribed;

    double totalFrom, totalTo;
    double rowSum;
    readonly List<Item> items = new();
    double contentH;

    int hoverCol = -1;
    int hoverBtn = -1;
    int pressed = -1;

    CopyState copy = CopyState.Idle;
    DispatcherTimer? copyTimer;

    /// <param name="animator">The host's animator; a private one is made when omitted.</param>
    public InsightsPanel(Animator? animator = null)
    {
        anim = animator ?? new Animator();
        Width = PanelW;
        Height = PanelH;
        Focusable = true;
        FocusVisualStyle = null;
        SnapsToDevicePixels = true;
        AutomationProperties.SetName(this, "Insights");

        intro = anim.Make(1, 0.8, 1.0, 0.001);
        countP = anim.Make(1, 0.7, 1.0, 0.001);
        scrollS = anim.Make(0, 0.22, 1.0, 0.05);
        for (var i = 0; i < hv.Length; i++) hv[i] = anim.Make(0, 0.18, 1.0, 0.002);
        IsVisibleChanged += OnVisibleChanged;
    }

    double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    // MARK: host API

    /// <param name="rows">Every model with spend in the period, highest first (not capped at the sidebar's six).</param>
    public void Update(Insights insights, IReadOnlyList<UsageRow> rows, string symbol, DataMode mode, bool scanning)
    {
        var shown = ShownTotal;
        var periodChanged = hasPeriod && insights.Period != lastPeriod;
        hasPeriod = true;
        lastPeriod = insights.Period;
        selected = insights.Period;

        data = insights;
        this.rows = rows.ToList();
        this.symbol = symbol;
        this.mode = mode;
        this.scanning = scanning;
        now = DateTime.Now;
        rowSum = this.rows.Sum(r => r.Spent);
        byId = new Dictionary<string, UsageRow>();
        foreach (var r in this.rows) byId[r.Id] = r;
        BuildItems();

        var live = IsVisible && animate;
        if (insights.Spent != totalTo)
        {
            totalFrom = shown;
            totalTo = insights.Spent;
            if (live) Restart(countP);
            else
            {
                totalFrom = totalTo;
                Animator.Snap(countP, 1);
            }
        }
        if (periodChanged)
        {
            ResetScroll();
            if (live) Restart(intro);
        }
        ClampScroll();
        if (hoverCol >= data.Slots.Count) hoverCol = -1;
        InvalidateVisual();
    }

    /// <summary>Called when the panel becomes visible: plays the opening motion unless animations are off.</summary>
    public void Opened(bool animate)
    {
        this.animate = animate && SystemParameters.ClientAreaAnimation;
        Subscribe();
        now = DateTime.Now;
        hoverCol = -1;
        hoverBtn = -1;
        pressed = -1;
        ResetCopy();
        foreach (var s in hv) Animator.Snap(s, 0);
        ResetScroll();
        totalFrom = 0;
        Restart(countP);
        Restart(intro);
        Focus();
        InvalidateVisual();
    }

    // MARK: animation plumbing

    double ShownTotal => totalFrom + (totalTo - totalFrom) * countP.Value;

    void Restart(Spring s)
    {
        if (animate)
        {
            Animator.Snap(s, 0);
            anim.Set(s, 1);
        }
        else Animator.Snap(s, 1);
    }

    void ResetScroll() => Animator.Snap(scrollS, 0);

    void Subscribe()
    {
        if (subscribed) return;
        subscribed = true;
        anim.Frame += OnFrame;
    }

    void Unsubscribe()
    {
        if (!subscribed) return;
        subscribed = false;
        anim.Frame -= OnFrame;
    }

    void OnFrame() => InvalidateVisual();

    void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Subscribe();
            return;
        }
        // Hidden: finish every motion at once so the animator stops asking for frames.
        Unsubscribe();
        foreach (var s in new[] { intro, countP, scrollS }) Animator.Snap(s, s.Target);
        foreach (var s in hv) Animator.Snap(s, 0);
        totalFrom = totalTo;
        Animator.Snap(countP, 1);
        hoverCol = -1;
        hoverBtn = -1;
        pressed = -1;
        ResetCopy();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateVisual();
    }

    // MARK: derived state

    bool HasData => rows.Count > 0 || data.Spent > 0 || data.Requests > 0 || data.Tokens > 0;

    bool IsManual => mode == DataMode.Manual || !data.HasHistory;

    Body CurrentBody => !HasData ? (scanning ? Body.Scanning : Body.Empty) : (IsManual ? Body.Manual : Body.Full);

    bool HasChart => CurrentBody == Body.Full && data.Slots.Count > 0;

    Geo CurrentGeo => new(HasChart);

    Rect ChartArea => new(Ix.Pad, Ix.ChartTop, PanelW - 2 * Ix.Pad, Ix.ChartH);

    Rect CloseRect => new(PanelW - Ix.Pad - Ix.CloseSize, Ix.CloseTop, Ix.CloseSize, Ix.CloseSize);

    Rect PillRect(int i)
    {
        var w = (PanelW - 2 * Ix.Pad - 2 * Ix.PillInset) / 3;
        return new Rect(Ix.Pad + Ix.PillInset + i * w, Ix.PillsTop + Ix.PillInset, w, Ix.PillsH - 2 * Ix.PillInset);
    }

    Rect CopyRect => new(PanelW - Ix.Pad - Ix.BtnW, Ix.BtnTop, Ix.BtnW, Ix.BtnH);

    Rect ListRect
    {
        get
        {
            var g = CurrentGeo;
            return new Rect(0, g.ListTop, PanelW, g.ListH);
        }
    }

    bool HasList => CurrentBody == Body.Manual || CurrentBody == Body.Full;

    double MaxScroll => Math.Max(0, contentH - CurrentGeo.ListH);

    void BuildItems()
    {
        items.Clear();
        var y = 0.0;
        if (rows.Count > 0)
        {
            items.Add(new Item { Kind = 0, Title = "Models", Y = y, H = Ix.ListHeadH });
            y += Ix.ListHeadH;
            foreach (var r in rows)
            {
                items.Add(new Item { Kind = 1, Row = r, Y = y, H = Ix.RowH });
                y += Ix.RowH;
            }
        }
        if (!IsManual && data.Projects.Count > 0)
        {
            if (y > 0) y += Ix.BlockGap;
            items.Add(new Item { Kind = 0, Title = "Projects", Y = y, H = Ix.ListHeadH });
            y += Ix.ListHeadH;
            foreach (var p in data.Projects.Take(5))
            {
                items.Add(new Item { Kind = 2, Project = p, Y = y, H = Ix.RowH });
                y += Ix.RowH;
            }
        }
        contentH = y + 4;
    }

    void ClampScroll()
    {
        var max = MaxScroll;
        if (scrollS.Target > max) Animator.Snap(scrollS, max);
        else if (scrollS.Value > max) Animator.Snap(scrollS, Math.Min(scrollS.Target, max));
    }

    // MARK: input

    int HitButton(Point p)
    {
        if (Inflate(CloseRect, 3).Contains(p)) return HitClose;
        for (var i = 0; i < 3; i++) if (PillRect(i).Contains(p)) return HitPill0 + i;
        if (CopyEnabled && CopyRect.Contains(p)) return HitCopy;
        return -1;
    }

    static Rect Inflate(Rect r, double d) => new(r.Left - d, r.Top - d, r.Width + 2 * d, r.Height + 2 * d);

    bool CopyEnabled => HasData;

    int HitColumn(Point p)
    {
        if (!HasChart) return -1;
        var area = ChartArea;
        if (p.Y < area.Top || p.Y > area.Bottom) return -1;
        return BarChart.ColumnAt(area, data.Slots.Count, p.X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        SetHover(HitButton(p), HitColumn(p));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (pressed < 0) SetHover(-1, -1);
    }

    void SetHover(int btn, int col)
    {
        if (btn != hoverBtn)
        {
            if (hoverBtn >= 0) anim.Set(hv[hoverBtn], 0);
            if (btn >= 0) anim.Set(hv[btn], 1);
            hoverBtn = btn;
            Cursor = btn >= 0 ? Cursors.Hand : Cursors.Arrow;
            InvalidateVisual();
        }
        if (col != hoverCol)
        {
            hoverCol = col;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var p = e.GetPosition(this);
        pressed = HitButton(p);
        if (pressed >= 0) CaptureMouse();
        Focus();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var id = pressed;
        pressed = -1;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (id < 0) return;
        var p = e.GetPosition(this);
        var over = HitButton(p);
        SetHover(over, HitColumn(p));
        if (over == id) Activate(id);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        pressed = -1;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var p = e.GetPosition(this);
        var max = MaxScroll;
        if (!HasList || max <= 0 || !ListRect.Contains(p))
        {
            base.OnMouseWheel(e);
            return;
        }
        var target = Math.Max(0, Math.Min(max, scrollS.Target - e.Delta * 0.55));
        if (animate) anim.Set(scrollS, target);
        else Animator.Snap(scrollS, target);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
        {
            CloseRequested?.Invoke();
            e.Handled = true;
        }
    }

    void Activate(int id)
    {
        if (id == HitClose) CloseRequested?.Invoke();
        else if (id >= HitPill0 && id < HitPill0 + 3)
        {
            var p = (Period)(id - HitPill0);
            if (p == selected) return;
            selected = p;
            InvalidateVisual();
            PeriodPicked?.Invoke(p);
        }
        else if (id == HitCopy) DoCopy();
    }

    void DoCopy()
    {
        if (copy != CopyState.Idle || !CopyEnabled) return;
        var ok = false;
        try
        {
            ok = ShareCard.CopyToClipboard(ShareCard.Render(data, rows, symbol, mode, DateTime.Now));
        }
        catch (Exception)
        {
            // Rendering or the clipboard failed: the button says so.
        }
        copy = ok ? CopyState.Copied : CopyState.Failed;
        if (copyTimer == null)
        {
            copyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            copyTimer.Tick += (s, e) =>
            {
                copyTimer?.Stop();
                copy = CopyState.Idle;
                InvalidateVisual();
            };
        }
        copyTimer.Stop();
        copyTimer.Start();
        InvalidateVisual();
    }

    void ResetCopy()
    {
        copyTimer?.Stop();
        copy = CopyState.Idle;
    }

    // MARK: drawing

    protected override void OnRender(DrawingContext dc)
    {
        var dpi = Dpi;
        // The painted background makes the whole panel hit-testable.
        dc.DrawRoundedRectangle(Theme.Panel, BorderPen, new Rect(0.5, 0.5, PanelW - 1, PanelH - 1), 28, 28);

        DrawHeader(dc, dpi);
        DrawPills(dc, dpi);
        DrawTotal(dc, dpi);

        var body = CurrentBody;
        var g = CurrentGeo;
        switch (body)
        {
            case Body.Scanning:
            case Body.Empty:
                DrawMessage(dc, dpi, body == Body.Scanning);
                break;
            default:
                DrawChart(dc, dpi, g);
                DrawStats(dc, dpi, g);
                DrawList(dc, dpi, g);
                break;
        }
        DrawFooter(dc, dpi);
        if (HasChart && hoverCol >= 0 && hoverCol < data.Slots.Count && data.Slots[hoverCol].Start <= now)
            DrawTip(dc, dpi);
    }

    void DrawHeader(DrawingContext dc, double dpi)
    {
        var cy = Ix.CloseTop + Ix.CloseSize / 2;
        var title = Theme.Text("Insights", Ix.TitleSize, FontWeights.SemiBold, Theme.White(0.95), dpi);
        Ink.Left(dc, title, Ix.Pad, cy);
        if (mode == DataMode.Demo)
        {
            var tag = Theme.Text("Sample data", 10, FontWeights.Medium, Theme.White(0.75), dpi);
            var r = new Rect(Ix.Pad + title.Width + 10, cy - 9, tag.Width + 16, 18);
            dc.DrawRoundedRectangle(Theme.White(0.10), null, r, 9, 9);
            Ink.Center(dc, tag, r.Left + r.Width / 2, cy);
        }

        var h = hv[HitClose].Value;
        var c = CloseRect;
        dc.DrawEllipse(Theme.White(0.10 + 0.12 * h), null, new Point(c.Left + c.Width / 2, cy), c.Width / 2, c.Width / 2);
        var pen = new Pen(Theme.White(0.65 + 0.35 * h), 1.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var mx = c.Left + c.Width / 2;
        const double d = 3.6;
        dc.DrawLine(pen, new Point(mx - d, cy - d), new Point(mx + d, cy + d));
        dc.DrawLine(pen, new Point(mx - d, cy + d), new Point(mx + d, cy - d));
    }

    void DrawPills(DrawingContext dc, double dpi)
    {
        var track = new Rect(Ix.Pad, Ix.PillsTop, PanelW - 2 * Ix.Pad, Ix.PillsH);
        dc.DrawRoundedRectangle(Theme.White(0.06), null, track, Ix.PillsH / 2, Ix.PillsH / 2);
        string[] names = { "Today", "7 days", "30 days" };
        for (var i = 0; i < 3; i++)
        {
            var r = PillRect(i);
            var on = (int)selected == i;
            var h = hv[HitPill0 + i].Value;
            if (on) dc.DrawRoundedRectangle(Theme.White(0.18), null, r, r.Height / 2, r.Height / 2);
            else if (h > 0.01) dc.DrawRoundedRectangle(Theme.White(0.09 * h), null, r, r.Height / 2, r.Height / 2);
            var brush = on ? Theme.White(1) : Theme.White(0.62 + 0.3 * h);
            var t = Theme.Text(names[i], 12, on ? FontWeights.SemiBold : FontWeights.Medium, brush, dpi);
            Ink.Center(dc, t, r.Left + r.Width / 2, r.Top + r.Height / 2);
        }
    }

    void DrawTotal(DrawingContext dc, double dpi)
    {
        var avail = PanelW - Ix.Pad - Ix.RightColW - 8 - Ix.Pad;
        var finalText = Theme.Text(InsightsText.Money(totalTo, symbol), Ix.TotalSize, FontWeights.SemiBold, Brushes.White, dpi);
        var size = Ix.TotalSize;
        if (finalText.Width > avail && finalText.Width > 0) size = Math.Max(Ix.TotalMin, Ix.TotalSize * avail / finalText.Width);
        var shownText = InsightsText.Money(ShownTotal, symbol);
        var t = Theme.Text(shownText, size, FontWeights.SemiBold, Brushes.White, dpi);
        if (t.Width > avail) t.MaxTextWidth = avail;
        dc.DrawText(t, new Point(Ix.Pad, Ix.TotalTop + (Ix.TotalH - t.Height) / 2));

        var caption = Manual(CurrentBody) ? data.Period.Title() : data.Period.Title() + "  \u00B7  " + InsightsText.Range(data, false);
        var ct = Ink.Fit(caption, 11, FontWeights.Normal, Theme.White(0.58), dpi, PanelW - 2 * Ix.Pad);
        dc.DrawText(ct, new Point(Ix.Pad, Ix.TotalTop + Ix.TotalH + 1));

        // Change and forecast, right-aligned beside the total.
        if (CurrentBody != Body.Full) return;
        var hasChange = InsightsText.Change(data, out var dir, out var changeText);
        var forecast = InsightsText.ForecastLine(data, symbol);
        if (!hasChange && forecast == null) return;
        var right = PanelW - Ix.Pad;
        var mid = Ix.TotalTop + Ix.TotalH / 2;
        FormattedText? ft = forecast == null ? null : Ink.Fit(forecast, 11, FontWeights.Normal, Theme.White(0.62), dpi, Ix.RightColW);
        var gap = 4.0;
        double h1 = 0;
        FormattedText? ctx = null;
        var arrow = dir != 0 ? 14.0 : 0.0;
        if (hasChange)
        {
            ctx = Ink.Fit(changeText, 12, FontWeights.Medium, Theme.White(0.9), dpi, Ix.RightColW - arrow);
            h1 = ctx.Height;
        }
        var h2 = ft == null ? 0 : ft.Height;
        var total = h1 + h2 + (hasChange && ft != null ? gap : 0);
        var y = mid - total / 2;
        if (ctx != null)
        {
            dc.DrawText(ctx, new Point(right - ctx.Width, y));
            var cy = y + ctx.Height / 2;
            var ax = right - ctx.Width - 8;
            if (dir != 0) DrawTriangle(dc, ax, cy, dir > 0);
            y += h1 + gap;
        }
        if (ft != null) dc.DrawText(ft, new Point(right - ft.Width, y));
    }

    static bool Manual(Body b) => b == Body.Manual;

    static void DrawTriangle(DrawingContext dc, double cx, double cy, bool up)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            if (up)
            {
                ctx.BeginFigure(new Point(cx, cy - 3.5), true, true);
                ctx.LineTo(new Point(cx + 4, cy + 3), false, false);
                ctx.LineTo(new Point(cx - 4, cy + 3), false, false);
            }
            else
            {
                ctx.BeginFigure(new Point(cx, cy + 3.5), true, true);
                ctx.LineTo(new Point(cx + 4, cy - 3), false, false);
                ctx.LineTo(new Point(cx - 4, cy - 3), false, false);
            }
        }
        g.Freeze();
        dc.DrawGeometry(Theme.White(0.9), null, g);
    }

    void DrawMessage(DrawingContext dc, double dpi, bool reading)
    {
        var cx = PanelW / 2;
        var cy = (Ix.ChartTop + Ix.FooterLine) / 2 - 8;
        Icons.Draw(dc, "tray", new Point(cx, cy - 26), 26, Theme.White(0.55));
        var head = reading ? "Reading your logs" : "No usage yet";
        var sub = reading ? "This takes a moment the first time." : "Nothing recorded " + InsightsText.PeriodWord(data.Period) + ".";
        Ink.Center(dc, Theme.Text(head, 13, FontWeights.Medium, Theme.White(0.8), dpi), cx, cy + 2);
        Ink.Center(dc, Ink.Fit(sub, 11, FontWeights.Normal, Theme.White(0.58), dpi, PanelW - 2 * Ix.Pad), cx, cy + 22);
    }

    double GrowAt(int i, int n)
    {
        var p = intro.Value;
        if (p >= 0.999) return 1;
        var st = 0.5 / Math.Max(n, 1);
        var local = (p - i * st) / (1 - (n - 1) * st);
        return Math.Max(0, Math.Min(1, local));
    }

    void DrawChart(DrawingContext dc, double dpi, Geo g)
    {
        if (HasChart)
        {
            var n = data.Slots.Count;
            BarChart.Draw(dc, ChartArea, data.Slots, data.Period, now, symbol, ChartStyle, dpi, i => GrowAt(i, n), hoverCol);
            return;
        }
        string msg;
        if (IsManual) msg = "Manual mode has totals only, so there is no chart, forecast or project list.";
        else msg = "No time breakdown is available for this period.";
        var t = Theme.Text(msg, 12, FontWeights.Normal, Theme.White(0.6), dpi, PanelW - 2 * Ix.Pad);
        t.MaxLineCount = 2;
        dc.DrawText(t, new Point(Ix.Pad, g.ChartTop + 2));
    }

    void DrawStats(DrawingContext dc, double dpi, Geo g)
    {
        var w = (PanelW - 2 * Ix.Pad - 3 * Ix.StatGap) / 4;
        var live = !IsManual;
        string saved = data.CacheSaved > 0 ? "saved " + Fmt.MoneyShort(data.CacheSaved, symbol) : "";
        (string Label, string Value, string Sub)[] cells =
        {
            ("Requests", live || data.Requests > 0 ? Fmt.Count(data.Requests) : "\u2014", ""),
            ("Tokens", Fmt.Tokens(data.Tokens), ""),
            ("Last hour", live ? InsightsText.Money(data.LastHour, symbol) : "\u2014", ""),
            ("Cached", live && data.Tokens > 0 ? Fmt.Percent(data.CacheHitRate) : "\u2014", live ? saved : ""),
        };
        for (var i = 0; i < 4; i++)
        {
            var r = new Rect(Ix.Pad + i * (w + Ix.StatGap), g.StatsTop, w, Ix.StatsH);
            dc.DrawRoundedRectangle(Theme.White(0.055), null, r, 10, 10);
            var inner = w - 20;
            var label = Ink.Fit(cells[i].Label, 10, FontWeights.Normal, Theme.White(0.6), dpi, inner, 1);
            dc.DrawText(label, new Point(r.Left + 10, r.Top + 8));
            var value = Ink.Fit(cells[i].Value, 15, FontWeights.SemiBold, Brushes.White, dpi, inner);
            dc.DrawText(value, new Point(r.Left + 10, r.Top + 22));
            if (cells[i].Sub.Length > 0)
            {
                var sub = Ink.Fit(cells[i].Sub, 10, FontWeights.Normal, Theme.White(0.6), dpi, inner, 1);
                dc.DrawText(sub, new Point(r.Left + 10, r.Top + 40));
            }
        }
    }

    void DrawList(DrawingContext dc, double dpi, Geo g)
    {
        if (items.Count == 0) return;
        var view = new Rect(0, g.ListTop, PanelW, g.ListH);
        var scroll = scrollS.Value;
        dc.PushClip(new RectangleGeometry(view));
        foreach (var it in items)
        {
            var top = g.ListTop + it.Y - scroll;
            if (top + it.H < g.ListTop - 1 || top > g.ListBottom + 1) continue;
            var cy = top + it.H / 2;
            if (it.Kind == 0)
            {
                var t = Theme.Text(it.Title, 11, FontWeights.SemiBold, Theme.White(0.72), dpi);
                Ink.Left(dc, t, Ix.Pad, top + it.H - 10);
            }
            else if (it.Kind == 1 && it.Row != null) DrawModelRow(dc, dpi, it.Row, cy);
            else if (it.Kind == 2 && it.Project != null) DrawProjectRow(dc, dpi, it.Project, cy);
        }
        var max = MaxScroll;
        if (scroll > 1)
            dc.DrawRectangle(FadeTop, null, new Rect(0, g.ListTop, PanelW, Ix.FadeH));
        if (max > 0 && scroll < max - 1)
            dc.DrawRectangle(FadeBottom, null, new Rect(0, g.ListBottom - Ix.FadeH, PanelW, Ix.FadeH));
        dc.Pop();

        if (max > 0)
        {
            var trackH = g.ListH;
            var thumbH = Math.Max(24, trackH * trackH / contentH);
            var thumbY = g.ListTop + (trackH - thumbH) * (scroll / max);
            dc.DrawRoundedRectangle(Theme.White(0.22), null, new Rect(PanelW - 9, thumbY, 3, thumbH), 1.5, 1.5);
        }
    }

    void DrawModelRow(DrawingContext dc, double dpi, UsageRow r, double cy)
    {
        var color = Theme.PaletteColor(r.ColorIndex);
        var c = new Point(Ix.Pad + 8, cy);
        dc.DrawEllipse(Theme.Brush(color, 0.92), null, c, 8, 8);
        Icons.Draw(dc, r.Icon, c, 10, Brushes.Black, 1.3);

        var name = Theme.Text(r.Name, 12, FontWeights.Medium, Theme.White(0.92), dpi, Ix.ModelNameR - Ix.NameL);
        Ink.Left(dc, name, Ix.NameL, cy);

        var share = rowSum > 0 && r.HasRates ? r.Spent / rowSum : 0;
        var bar = new Rect(Ix.ModelBarL, cy - 2, Ix.ModelBarW, 4);
        dc.DrawRoundedRectangle(Theme.White(0.09), null, bar, 2, 2);
        if (share > 0)
            dc.DrawRoundedRectangle(Theme.Brush(color), null, new Rect(bar.Left, bar.Top, Math.Max(3, bar.Width * Math.Min(1, share)), bar.Height), 2, 2);

        if (r.HasRates)
        {
            var spend = Ink.Fit(InsightsText.Money(r.Spent, symbol), 12, FontWeights.Medium, Theme.White(0.92), dpi, Ix.SpendR - (Ix.ModelBarL + Ix.ModelBarW + 8));
            Ink.Right(dc, spend, Ix.SpendR, cy);
            Ink.Right(dc, Theme.Text(rowSum > 0 ? Fmt.Percent(share) : "\u2014", 12, FontWeights.Normal, Theme.White(0.62), dpi), Ix.PctR, cy);
        }
        else
        {
            Ink.Right(dc, Theme.Text("No rates", 11, FontWeights.Normal, Theme.White(0.6), dpi), Ix.SpendR, cy);
            Ink.Right(dc, Theme.Text("\u2014", 12, FontWeights.Normal, Theme.White(0.62), dpi), Ix.PctR, cy);
        }
    }

    void DrawProjectRow(DrawingContext dc, double dpi, ProjectUsage p, double cy)
    {
        var name = Theme.Text(p.Name.Length == 0 ? "Unknown" : p.Name, 12, FontWeights.Medium, Theme.White(0.92), dpi, Ix.ProjNameR - Ix.Pad);
        Ink.Left(dc, name, Ix.Pad, cy);
        var req = Theme.Text(Fmt.Count(p.Requests) + " req", 11, FontWeights.Normal, Theme.White(0.6), dpi, Ix.ProjReqR - Ix.ProjNameR - 4);
        Ink.Right(dc, req, Ix.ProjReqR, cy);
        var bar = new Rect(Ix.ProjBarL, cy - 2, Ix.ProjBarW, 4);
        dc.DrawRoundedRectangle(Theme.White(0.09), null, bar, 2, 2);
        if (data.Spent > 0 && p.Spent > 0)
            dc.DrawRoundedRectangle(Theme.White(0.5), null, new Rect(bar.Left, bar.Top, Math.Max(3, bar.Width * Math.Min(1, p.Spent / data.Spent)), bar.Height), 2, 2);
        var spend = Ink.Fit(InsightsText.Money(p.Spent, symbol), 12, FontWeights.Medium, Theme.White(0.92), dpi, PanelW - Ix.Pad - (Ix.ProjBarL + Ix.ProjBarW + 8));
        Ink.Right(dc, spend, PanelW - Ix.Pad, cy);
    }

    void DrawFooter(DrawingContext dc, double dpi)
    {
        dc.DrawLine(RulePen, new Point(Ix.Pad, Ix.FooterLine + 0.5), new Point(PanelW - Ix.Pad, Ix.FooterLine + 0.5));
        var cy = Ix.BtnTop + Ix.BtnH / 2;
        var note = Theme.Text("Estimated at API list prices", 11, FontWeights.Normal, Theme.White(0.58), dpi, PanelW - 2 * Ix.Pad - Ix.BtnW - 12);
        Ink.Left(dc, note, Ix.Pad, cy);

        var r = CopyRect;
        var h = hv[HitCopy].Value;
        var enabled = CopyEnabled;
        var fill = copy == CopyState.Idle ? 0.10 + (enabled ? 0.12 * h : 0) : 0.16;
        dc.DrawRoundedRectangle(Theme.White(fill), null, r, r.Height / 2, r.Height / 2);
        var label = copy == CopyState.Copied ? "Copied" : copy == CopyState.Failed ? "Copy failed" : "Copy image";
        var brush = !enabled ? Theme.White(0.4) : copy == CopyState.Failed ? Theme.Red : Theme.White(0.82 + 0.18 * h);
        var t = Theme.Text(label, 12, FontWeights.Medium, brush, dpi);
        if (copy == CopyState.Copied)
        {
            var total = 12 + 6 + t.Width;
            var x = r.Left + (r.Width - total) / 2;
            var pen = new Pen(Theme.White(0.95), 1.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            dc.DrawLine(pen, new Point(x + 1, cy + 0.5), new Point(x + 4.5, cy + 4));
            dc.DrawLine(pen, new Point(x + 4.5, cy + 4), new Point(x + 11, cy - 3.5));
            dc.DrawText(t, new Point(x + 18, cy - t.Height / 2));
        }
        else Ink.Center(dc, t, r.Left + r.Width / 2, cy);
    }

    void DrawTip(DrawingContext dc, double dpi)
    {
        var slot = data.Slots[hoverCol];
        var head = Theme.Text(InsightsText.SlotTitle(slot, data.Period), 11, FontWeights.Normal, Theme.White(0.65), dpi);
        var total = Theme.Text(slot.Spent > 0 ? InsightsText.Money(slot.Spent, symbol) : "No usage", 15, FontWeights.SemiBold,
                               slot.Spent > 0 ? Brushes.White : Theme.White(0.65), dpi);

        var ordered = slot.ByModel.Where(kv => kv.Value > 0)
                          .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).ToList();
        var top = ordered.Take(4).ToList();
        var rest = ordered.Skip(4).ToList();
        var lines = top.Count + (rest.Count > 0 ? 1 : 0);

        const double padX = 12, padY = 10, lineH = 17;
        var h = padY + 14 + 22 + (lines > 0 ? 8 + lines * lineH : 0) + padY - 4;
        var w = Ix.TipW;

        var col = BarChart.Column(ChartArea, data.Slots.Count, hoverCol);
        var x = col.Right + 10;
        if (x + w > PanelW - 8) x = col.Left - 10 - w;
        x = Math.Max(8, Math.Min(x, PanelW - 8 - w));
        var y = Math.Max(8, Math.Min(Ix.ChartTop - 2, PanelH - 8 - h));
        var box = new Rect(x, y, w, h);
        dc.DrawRoundedRectangle(TipFill, TipPen, box, 10, 10);

        dc.DrawText(head, new Point(x + padX, y + padY));
        dc.DrawText(total, new Point(x + padX, y + padY + 14));

        var ly = y + padY + 14 + 22 + 8 + lineH / 2 - 4;
        foreach (var kv in top)
        {
            byId.TryGetValue(kv.Key, out var row);
            var color = Theme.PaletteColor(row?.ColorIndex ?? 0);
            dc.DrawEllipse(Theme.Brush(color), null, new Point(x + padX + 3, ly), 3, 3);
            var val = Theme.Text(InsightsText.Money(kv.Value, symbol), 11, FontWeights.Medium, Theme.White(0.92), dpi);
            Ink.Right(dc, val, x + w - padX, ly);
            var name = Theme.Text(row?.Name ?? kv.Key, 11, FontWeights.Normal, Theme.White(0.75), dpi, w - 2 * padX - 14 - val.Width - 6);
            Ink.Left(dc, name, x + padX + 12, ly);
            ly += lineH;
        }
        if (rest.Count > 0)
        {
            dc.DrawEllipse(null, new Pen(Theme.White(0.5), 1), new Point(x + padX + 3, ly), 2.5, 2.5);
            var val = Theme.Text(InsightsText.Money(rest.Sum(kv => kv.Value), symbol), 11, FontWeights.Medium, Theme.White(0.92), dpi);
            Ink.Right(dc, val, x + w - padX, ly);
            Ink.Left(dc, Theme.Text(rest.Count + " more", 11, FontWeights.Normal, Theme.White(0.75), dpi), x + padX + 12, ly);
        }
    }
}
