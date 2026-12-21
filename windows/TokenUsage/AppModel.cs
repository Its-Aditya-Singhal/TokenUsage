using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace TokenUsage;

public sealed class UsageRow
{
    public string Id = "";
    public string Name = "";
    public string Icon = "cpu";
    public int ColorIndex;
    public ModelUsage Usage;
    /// <summary>Display currency.</summary>
    public double Spent;
    public double Budget;
    /// <summary>Effective USD/MTok rates used for the estimate.</summary>
    public Rates Rates = Rates.Zero;
    public int Requests;

    public double Left => Budget - Spent;
    public double Fraction => Budget > 0 ? Spent / Budget : 0;
    public bool HasRates => !Rates.IsZero;

    public bool SameAs(UsageRow o) =>
        Id == o.Id && Name == o.Name && Icon == o.Icon && ColorIndex == o.ColorIndex && Spent == o.Spent
        && Budget == o.Budget && Requests == o.Requests && Usage.Total.Total == o.Usage.Total.Total;
}

/// <summary>Geometry shared by the drawing and the mouse hit-testing. Origin is the window's top-left, in DIPs.</summary>
public readonly struct Layout
{
    public const double W = 470;
    public const double H = 720;
    public const double TabCY = 330;
    public const double TabW = 14;
    public const double TabH = 58;
    public const double SidebarW = 78;
    public const double RowH = 74;
    public const double RowGap = 6;
    public const double PadV = 16;
    public const double GearD = 42;
    public const double CardW = 238;
    public const double CardH = 86;
    public const double CardOverlap = 22;
    public const double SettingsW = 372;
    public const double SettingsH = 480;
    public const int MaxRows = 6;

    public readonly int N;

    public Layout(int n) { N = n; }

    public double SidebarH => N == 0 ? 96 : PadV * 2 + N * RowH + (N - 1) * RowGap;

    public Rect SidebarRect => new(W - SidebarW, TabCY - SidebarH / 2, SidebarW, SidebarH);

    public Rect TabRect => new(W - TabW, TabCY - TabH / 2, TabW, TabH);

    public Rect RowRect(int i) => new(W - SidebarW, SidebarRect.Top + PadV + i * (RowH + RowGap), SidebarW, RowH);

    public Rect CardRect(int i)
    {
        var r = RowRect(i);
        return new Rect(SidebarRect.Left - CardW + CardOverlap, r.Top + r.Height / 2 - CardH / 2, CardW, CardH);
    }

    public Point GearCenter(bool settings)
    {
        var y = SidebarRect.Bottom + 16 + GearD / 2;
        if (settings) y = Math.Max(y, 10 + SettingsH + 14 + GearD / 2 - 12);
        return new Point(W - SidebarW / 2, y);
    }

    public Rect GearRect(bool settings)
    {
        var c = GearCenter(settings);
        return new Rect(c.X - GearD / 2, c.Y - GearD / 2, GearD, GearD);
    }

    public Rect SettingsRect
    {
        get
        {
            var g = GearCenter(true);
            var right = g.X - 12;
            var bottom = g.Y - 12;
            return new Rect(right - SettingsW, bottom - SettingsH, SettingsW, SettingsH);
        }
    }

    /// <summary>The pin button inside a card.</summary>
    public Rect PinRect(int i)
    {
        var c = CardRect(i);
        return new Rect(c.Right - (CardOverlap + 10) - 20, c.Top + 11.5, 20, 20);
    }

    public static Rect Inflate(Rect r, double dx, double dy)
    {
        r.Inflate(dx, dy);
        return r;
    }

    public static Rect Union(Rect a, Rect b)
    {
        a.Union(b);
        return a;
    }
}

public sealed class AppModel
{
    public enum Phase { Collapsed, Sidebar, Settings }
    public enum Tab { Sidebar, Costs }

    public Phase CurrentPhase { get; private set; } = Phase.Collapsed;
    public Tab SettingsTab = Tab.Sidebar;
    public string? Hovered { get; private set; }
    public string? Pinned { get; private set; }
    public Settings Settings { get; private set; }
    public Settings Draft { get; private set; }
    public List<UsageRow> Rows { get; private set; } = new();
    public bool Scanning { get; private set; }
    public DateTime? LastScan { get; private set; }
    public int LastScanFiles { get; private set; }
    public bool ShowUsageDetails;
    public bool ShowEditRates;

    /// <summary>Raised after any change the views draw.</summary>
    public event Action? Changed;
    /// <summary>Raised when the settings panel should rebuild (opened, or the draft was replaced).</summary>
    public event Action? DraftReplaced;

    List<UsageRecord> records = new();
    readonly LogScanner scanner = new();
    DispatcherTimer? refreshTimer;
    long? hoverStart;
    long lastInside;

    public AppModel()
    {
        Settings = Settings.Load();
        Draft = Settings.Clone();
        Recompute();
    }

    public Layout Layout => new(Math.Min(Rows.Count, Layout.MaxRows));

    public string? ShownModel => Hovered ?? Pinned;

    public int? ShownIndex
    {
        get
        {
            var id = ShownModel;
            if (id == null) return null;
            var i = Rows.FindIndex(r => r.Id == id);
            return i < 0 ? null : i;
        }
    }

    public int RequestCount => records.Count;

    void Notify() => Changed?.Invoke();

    // MARK: data

    public void Start()
    {
        Refresh();
        refreshTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(60) };
        refreshTimer.Tick += (_, _) => Refresh();
        refreshTimer.Start();
    }

    public async void Refresh()
    {
        Recompute(); // rolls the period over at midnight
        if (!(Settings.Mode == DataMode.Live || Draft.Mode == DataMode.Live) || Scanning) return;
        Scanning = true;
        Notify();
        ScanResult result;
        try
        {
            result = await scanner.ScanAsync();
        }
        catch
        {
            Scanning = false;
            Notify();
            return;
        }
        Scanning = false;
        LastScan = DateTime.Now;
        LastScanFiles = result.Files;
        if (result.Changed || records.Count == 0)
        {
            records = result.Records;
            EnsurePricing(records.Select(r => r.Model).ToHashSet());
        }
        Recompute();
        Notify();
    }

    void EnsurePricing(HashSet<string> ids)
    {
        static bool Add(Settings s, IEnumerable<string> ids)
        {
            var added = false;
            foreach (var id in ids.OrderBy(x => x, StringComparer.Ordinal))
            {
                if (s.Models.Any(m => m.Id == id)) continue;
                s.Models.Add(Catalog.Unknown(id, s.Models.Count));
                added = true;
            }
            return added;
        }
        if (Add(Settings, ids)) Settings.Save();
        Add(Draft, ids);
    }

    /// <summary>Replaces the rows only when they changed.</summary>
    public void Recompute()
    {
        var fresh = RowsFor(Settings);
        if (fresh.Count != Rows.Count || fresh.Where((r, i) => !r.SameAs(Rows[i])).Any()) Rows = fresh;
        if (Pinned != null && !Rows.Any(r => r.Id == Pinned)) Pinned = null;
    }

    public Dictionary<string, ModelUsage> UsageByModel(Settings s, DateTime startUtc)
    {
        var thresholds = new Dictionary<string, double?>();
        foreach (var m in s.Models) thresholds.TryAdd(m.Id, m.LongThreshold);
        var outMap = new Dictionary<string, ModelUsage>();
        foreach (var r in records)
        {
            if (r.Date < startUtc) continue;
            outMap.TryGetValue(r.Model, out var u);
            if (thresholds.TryGetValue(r.Model, out var t) && t != null && r.Tokens.Prompt > t.Value) u.Long += r.Tokens;
            else u.Standard += r.Tokens;
            u.Requests += 1;
            outMap[r.Model] = u;
        }
        return outMap;
    }

    public List<UsageRow> RowsFor(Settings s)
    {
        double days = s.Period.Days();
        switch (s.Mode)
        {
            case DataMode.Demo:
                return s.DemoModels.Select((m, i) =>
                {
                    Catalog.DemoTokens.TryGetValue(m.Id, out var baseTokens);
                    var tokens = baseTokens.Scaled(Catalog.DemoFactor(i, s.Period));
                    var usage = new ModelUsage { Standard = tokens, Requests = (int)(tokens.Total / 9_000) };
                    return new UsageRow
                    {
                        Id = m.Id, Name = m.Name, Icon = m.Icon, ColorIndex = m.ColorIndex, Usage = usage,
                        Spent = m.Cost(usage, s.DemoMultiplier), Budget = m.MonthlyBudget * days / 30,
                        Rates = m.Rates.Scaled(s.DemoMultiplier), Requests = usage.Requests,
                    };
                }).ToList();

            case DataMode.Manual:
            {
                var list = new List<UsageRow>();
                foreach (var m in s.Models.Where(m => m.Visible))
                {
                    if (!s.ManualTokens.TryGetValue(m.Id, out var tokens) || tokens.Total <= 0) continue;
                    list.Add(Row(m, new ModelUsage { Standard = tokens }, s, days));
                }
                return list.OrderByDescending(r => r.Spent).Take(Layout.MaxRows).ToList();
            }

            default:
            {
                var usage = UsageByModel(s, s.Period.Start());
                var list = new List<UsageRow>();
                foreach (var m in s.Models.Where(m => m.Visible))
                    if (usage.TryGetValue(m.Id, out var u) && u.Total.Total > 0) list.Add(Row(m, u, s, days));
                if (list.Count == 0)
                {
                    // Nothing yet in this period: show the models used recently at 0%.
                    var recent = UsageByModel(s, Period.Month.Start());
                    list = s.Models.Where(m => m.Visible && recent.ContainsKey(m.Id))
                        .OrderByDescending(m => m.Cost(recent[m.Id]))
                        .Take(3)
                        .Select(m => Row(m, new ModelUsage(), s, days))
                        .ToList();
                }
                return list.OrderByDescending(r => r.Spent).Take(Layout.MaxRows).ToList();
            }
        }
    }

    static UsageRow Row(ModelPricing m, ModelUsage u, Settings s, double days) => new()
    {
        Id = m.Id, Name = m.Name, Icon = m.Icon, ColorIndex = m.ColorIndex, Usage = u,
        Spent = m.Cost(u) * s.Rate, Budget = m.MonthlyBudget * days / 30 * s.Rate,
        Rates = m.Rates, Requests = u.Requests,
    };

    /// <summary>Models whose rates can be edited for the draft's mode.</summary>
    public List<string> EditableModelIds(Settings s)
    {
        switch (s.Mode)
        {
            case DataMode.Demo: return s.DemoModels.Select(m => m.Id).ToList();
            case DataMode.Manual: return s.Models.Select(m => m.Id).ToList();
            default:
                var recent = UsageByModel(s, Period.Month.Start());
                var used = s.Models.Where(m => recent.ContainsKey(m.Id))
                    .OrderByDescending(m => m.Cost(recent[m.Id]))
                    .Select(m => m.Id).ToList();
                return used.Count == 0 ? s.Models.Select(m => m.Id).ToList() : used;
        }
    }

    // MARK: actions

    public void OpenSettings()
    {
        Draft = Settings.Clone();
        SettingsTab = Tab.Sidebar;
        Hovered = null;
        CurrentPhase = Phase.Settings;
        DraftReplaced?.Invoke();
        Notify();
        if (Draft.Mode == DataMode.Live && records.Count == 0) Refresh();
    }

    public void CloseSettings()
    {
        Draft = Settings.Clone();
        CurrentPhase = Phase.Collapsed;
        Pinned = null;
        Notify();
    }

    public void SaveChanges()
    {
        var modeChanged = Draft.Mode != Settings.Mode;
        Settings = Draft.Clone();
        Settings.Save();
        Recompute();
        Notify();
        if (modeChanged && Settings.Mode == DataMode.Live) Refresh();
    }

    public void TogglePin(string id)
    {
        Pinned = Pinned == id ? null : id;
        Notify();
    }

    /// <summary>A click in window coordinates. Returns true when it hit something.</summary>
    public bool Click(Point p)
    {
        var L = Layout;
        switch (CurrentPhase)
        {
            case Phase.Sidebar:
                if (ShownIndex is int i)
                {
                    if (Layout.Inflate(L.PinRect(i), 4, 4).Contains(p)) { TogglePin(Rows[i].Id); return true; }
                    if (L.CardRect(i).Contains(p) && p.X < L.SidebarRect.Left) return true;
                }
                for (var k = 0; k < Math.Min(Rows.Count, Layout.MaxRows); k++)
                {
                    if (L.RowRect(k).Contains(p)) { TogglePin(Rows[k].Id); return true; }
                }
                if (L.GearRect(false).Contains(p)) { OpenSettings(); return true; }
                return false;
            case Phase.Settings:
                if (L.GearRect(true).Contains(p)) { CloseSettings(); return true; }
                return false;
            default:
                return false;
        }
    }

    // MARK: mouse

    public readonly record struct MouseResult(bool Interactive, double? Recheck = null);

    static double Seconds(long ticks) => (double)ticks / Stopwatch.Frequency;

    /// <summary>Called on mouse movement with the position in window coordinates (DIPs).</summary>
    public MouseResult HandleMouse(Point p)
    {
        var L = Layout;
        var now = Stopwatch.GetTimestamp();
        switch (CurrentPhase)
        {
            case Phase.Collapsed:
            {
                var zone = new Rect(Layout.W - 26, L.TabRect.Top - 18, 26, L.TabRect.Height + 36);
                if (zone.Contains(p))
                {
                    hoverStart ??= now;
                    var waited = Seconds(now - hoverStart.Value);
                    if (waited >= 0.06)
                    {
                        hoverStart = null;
                        lastInside = now;
                        CurrentPhase = Phase.Sidebar;
                        Notify();
                        return new MouseResult(true);
                    }
                    return new MouseResult(true, 0.06 - waited + 0.001);
                }
                hoverStart = null;
                return new MouseResult(false);
            }

            case Phase.Sidebar:
            {
                var gear = L.GearRect(false);
                var active = Layout.Union(Layout.Inflate(L.SidebarRect, 8, 14), Layout.Inflate(gear, 8, 8));
                var hit = Hovered;
                var inCard = false;
                if (ShownIndex is int i)
                {
                    var c = L.CardRect(i);
                    active = Layout.Union(active, Layout.Inflate(c, 6, 6));
                    inCard = c.Contains(p) && p.X < L.SidebarRect.Left;
                }
                // The cursor stops at the screen edge, so treat the far right column as part of the sidebar.
                var inside = active.Contains(p) || (p.X >= Layout.W - 2 && p.Y > L.SidebarRect.Top && p.Y < gear.Bottom);
                if (inside)
                {
                    lastInside = now;
                    if (!inCard)
                    {
                        var idx = -1;
                        for (var k = 0; k < Math.Min(Rows.Count, Layout.MaxRows); k++)
                        {
                            if (Layout.Inflate(L.RowRect(k), 0, Layout.RowGap / 2).Contains(p)) { idx = k; break; }
                        }
                        if (idx >= 0) hit = Rows[idx].Id;
                        else if (Layout.Inflate(gear, 8, 8).Contains(p) || p.Y < L.SidebarRect.Top + 4) hit = null;
                    }
                }
                else
                {
                    hit = null;
                }
                var changed = false;
                if (hit != Hovered) { Hovered = hit; changed = true; }
                var since = Seconds(now - lastInside);
                if (!inside && Pinned == null && since < 0.35)
                {
                    if (changed) Notify();
                    return new MouseResult(false, 0.35 - since + 0.001);
                }
                if (!inside && Pinned == null)
                {
                    Hovered = null;
                    CurrentPhase = Phase.Collapsed;
                    changed = true;
                }
                if (changed) Notify();
                return new MouseResult(inside);
            }

            default:
            {
                var active = Layout.Inflate(Layout.Union(L.SettingsRect, L.GearRect(true)), 4, 4);
                return new MouseResult(active.Contains(p));
            }
        }
    }
}
