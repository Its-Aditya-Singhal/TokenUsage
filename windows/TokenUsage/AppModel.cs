using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TokenUsage;

/// <summary>Geometry shared by the drawing and the mouse hit-testing. Origin is the window's top-left, in DIPs.</summary>
public readonly struct Layout
{
    public const double W = 470;
    public const double H = 720;
    public const double TabCY = 330;
    public const double TabW = 14;
    public const double TabH = 58;
    public const double SidebarW = 78;
    public const double HeaderH = 44;
    public const double RowH = 74;
    public const double RowGap = 6;
    public const double PadV = 16;
    public const double GearD = 42;
    public const double CardW = 252;
    public const double CardH = 136;
    public const double CardOverlap = 22;
    public const double PeekW = 236;
    public const double PeekH = 64;
    public const double SettingsW = 372;
    public const double SettingsH = 540;
    public const int MaxRows = 6;

    public readonly int N;

    public Layout(int n) { N = n; }

    /// <summary>Header, then the rows (or one empty slot).</summary>
    public double SidebarH => PadV * 2 + HeaderH + (N == 0 ? RowH : N * RowH + (N - 1) * RowGap);

    public Rect SidebarRect => new(W - SidebarW, TabCY - SidebarH / 2, SidebarW, SidebarH);

    public Rect TabRect => new(W - TabW, TabCY - TabH / 2, TabW, TabH);

    public Rect HeaderRect => new(W - SidebarW + 6, SidebarRect.Top + 10, SidebarW - 12, HeaderH - 6);

    public Rect RowRect(int i) => new(W - SidebarW, SidebarRect.Top + PadV + HeaderH + i * (RowH + RowGap), SidebarW, RowH);

    const double Clear = 38;

    static double Snap(double d) => d >= Clear ? d : (d < Clear / 2 ? 0 : Clear);

    /// <summary>
    /// The hover card for row i. Near the ends of the sidebar it snaps to the sidebar's edge (or to a clear distance
    /// from it) so it never leaves a sliver beside the rounded corner. With one ring it spans the whole sidebar.
    /// </summary>
    public Rect CardRect(int i)
    {
        var bar = SidebarRect;
        var mid = RowRect(i).Top + RowH / 2;
        var ideal = mid - CardH / 2;
        var top = bar.Top + Snap(ideal - bar.Top);
        var bottom = top + CardH;
        if (bar.Bottom - bottom < Clear)
        {
            bottom = bar.Bottom - Snap(bar.Bottom - (ideal + CardH));
            top = bottom - CardH;
            if (top - bar.Top < Clear) top = bar.Top;
        }
        return new Rect(bar.Left - CardW + CardOverlap, top, CardW, bottom - top);
    }

    /// <summary>The peek card sits just left of the collapsed tab.</summary>
    public Rect PeekRect => new(W - TabW - 8 - PeekW, TabCY - PeekH / 2, PeekW, PeekH);

    /// <summary>The gear sits under the sidebar; with a panel open it moves down so the panel (height panelH) clears the top.</summary>
    public Point GearCenter(double panelH)
    {
        var y = SidebarRect.Bottom + 16 + GearD / 2;
        if (panelH > 0) y = Math.Max(y, 10 + panelH + 14 + GearD / 2 - 12);
        return new Point(W - SidebarW / 2, y);
    }

    public Rect GearRect(double panelH)
    {
        var c = GearCenter(panelH);
        return new Rect(c.X - GearD / 2, c.Y - GearD / 2, GearD, GearD);
    }

    /// <summary>A panel of height panelH, above the gear and left of the sidebar edge.</summary>
    public Rect PanelRect(double width, double panelH)
    {
        var g = GearCenter(panelH);
        var right = g.X - 12;
        var bottom = g.Y - 12;
        return new Rect(right - width, bottom - panelH, width, panelH);
    }

    public Rect SettingsRect => PanelRect(SettingsW, SettingsH);

    public Rect InsightsRect => PanelRect(InsightsPanel.PanelW, InsightsPanel.PanelH);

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

/// <summary>What the peek card says.</summary>
public sealed record PeekInfo(string Title, string Detail, string Icon, int ColorIndex, bool Welcome);

public sealed class AppModel : IDisposable
{
    public enum Phase { Collapsed, Sidebar, Settings, Insights }
    public enum Tab { Sidebar, Costs }

    /// <summary>A model counts as live when its newest record is younger than this.</summary>
    public static readonly TimeSpan LiveWindow = TimeSpan.FromMinutes(3);
    const double MinScanGap = 5;      // seconds between scans while logs are busy
    const double PeekSeconds = 6;

    public Phase CurrentPhase { get; private set; } = Phase.Collapsed;
    public Tab SettingsTab = Tab.Sidebar;
    public string? Hovered { get; private set; }
    public string? Pinned { get; private set; }
    public Settings Settings { get; private set; }
    public Settings Draft { get; private set; }
    public bool Scanning { get; private set; }
    public DateTime? LastScan { get; private set; }
    public int LastScanFiles { get; private set; }
    public bool ShowUsageDetails;
    public bool ShowEditRates;
    /// <summary>The pointer is over the header.</summary>
    public bool HeaderHot { get; private set; }
    /// <summary>The sidebar was opened with the shortcut and stays until it is closed on purpose.</summary>
    public bool Held { get; private set; }
    /// <summary>The peek card to show while collapsed, if any.</summary>
    public PeekInfo? Peek { get; private set; }
    /// <summary>Set by the window when the shortcut could not be registered.</summary>
    public bool HotkeyConflict;

    /// <summary>Raised after any change the views draw.</summary>
    public event Action? Changed;
    /// <summary>Raised when the settings panel should rebuild (opened, or the draft was replaced).</summary>
    public event Action? DraftReplaced;

    readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    readonly LogScanner scanner = new();
    readonly object gate = new();
    List<UsageRecord> records = new();
    List<UsageRow> allRows = new();
    List<UsageRow> rows = new();
    Insights insights = new();
    int dataVersion, rowsAt = -1, insightsAt = -1;
    long insightsBucket = -1;

    // Scanning: paths reported by the watcher, merged until the next scan.
    readonly HashSet<string> pendingPaths = new();
    bool pendingFull = true;
    bool scanRunning, firstScanDone, started, disposed;
    long lastScanEnd;
    LogWatcher? watcher;
    DispatcherTimer? scanTimer, midnightTimer, liveTimer, peekTimer, welcomeTimer;
    AlertState? alertState;
    bool peekHovered;

    long? hoverStart;
    long lastInside;

    public AppModel()
    {
        Settings = Settings.Load();
        Draft = Settings.Clone();
    }

    /// <summary>The rows the sidebar shows: the top six by spend.</summary>
    public List<UsageRow> Rows
    {
        get { EnsureRows(); return rows; }
    }

    /// <summary>Every model with usage in the period.</summary>
    public List<UsageRow> AllRows
    {
        get { EnsureRows(); return allRows; }
    }

    public double Total => AllRows.Sum(r => r.Spent);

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

    /// <summary>Height of the panel in front of the gear, 0 when none is open.</summary>
    public double PanelH => CurrentPhase switch
    {
        Phase.Settings => Layout.SettingsH,
        Phase.Insights => InsightsPanel.PanelH,
        _ => 0,
    };

    public Insights CurrentInsights
    {
        get { EnsureInsights(); return insights; }
    }

    public bool IsLive(string id) =>
        CurrentInsights.LastActivity.TryGetValue(id, out var t) && DateTime.UtcNow - t < LiveWindow;

    /// <summary>The newest activity of a model, UTC, when it is live.</summary>
    public DateTime? LastActivity(string id) =>
        CurrentInsights.LastActivity.TryGetValue(id, out var t) ? t : null;

    void Notify() => Changed?.Invoke();

    /// <summary>While collapsed only the tab is drawn, so a data event needs no redraw.</summary>
    void NotifyIfVisible()
    {
        if (CurrentPhase != Phase.Collapsed || Peek != null) Notify();
    }

    void Invalidate() => dataVersion++;

    public void Recompute()
    {
        Invalidate();
        Notify();
    }

    // MARK: memoised data

    void EnsureRows()
    {
        if (rowsAt == dataVersion) return;
        rowsAt = dataVersion;
        var fresh = RowsFor(Settings);
        if (fresh.Count != allRows.Count || fresh.Where((r, i) => !r.SameAs(allRows[i])).Any())
        {
            allRows = fresh;
            rows = fresh.Count <= Layout.MaxRows ? fresh : fresh.GetRange(0, Layout.MaxRows);
        }
        if (Pinned != null && !rows.Any(r => r.Id == Pinned)) Pinned = null;
    }

    void EnsureInsights()
    {
        var now = DateTime.Now;
        var bucket = now.Ticks / TimeSpan.TicksPerMinute;
        if (insightsAt == dataVersion && insightsBucket == bucket) return;
        EnsureRows();
        insightsAt = dataVersion;
        insightsBucket = bucket;
        insights = Settings.Mode switch
        {
            DataMode.Live => Analytics.Compute(records, Settings, now),
            DataMode.Demo => Analytics.Spread(allRows, Settings.Period, now),
            _ => Analytics.Flat(allRows, Settings.Period),
        };
        ScheduleLiveExpiry();
    }

    // MARK: timers

    DispatcherTimer OneShot(TimeSpan after, Action action)
    {
        if (after < TimeSpan.FromMilliseconds(20)) after = TimeSpan.FromMilliseconds(20);
        var t = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = after };
        t.Tick += (_, _) =>
        {
            t.Stop();
            action();
        };
        t.Start();
        return t;
    }

    void ScheduleLiveExpiry()
    {
        liveTimer?.Stop();
        liveTimer = null;
        var now = DateTime.UtcNow;
        DateTime? next = null;
        foreach (var t in insights.LastActivity.Values)
        {
            var end = t + LiveWindow;
            if (end > now && (next == null || end < next)) next = end;
        }
        if (next == null) return;
        liveTimer = OneShot(next.Value - now + TimeSpan.FromMilliseconds(300), () =>
        {
            Notify();
            ScheduleLiveExpiry();
        });
    }

    void ScheduleMidnight()
    {
        midnightTimer?.Stop();
        var now = DateTime.Now;
        midnightTimer = OneShot(now.Date.AddDays(1).AddSeconds(1) - now, () =>
        {
            Invalidate();
            CheckAlerts();
            NotifyIfVisible();
            ScheduleMidnight();
        });
    }

    // MARK: data

    bool LiveWanted => Settings.Mode == DataMode.Live || Draft.Mode == DataMode.Live;

    public void Start()
    {
        started = true;
        alertState = AlertStore.Load();
        ScheduleMidnight();
        SystemEvents.PowerModeChanged += OnPowerMode;
        SystemEvents.TimeChanged += OnTimeChanged;
        ConfigureWatcher();
        if (LiveWanted) RequestScan(true);
        ArmWelcome();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        SystemEvents.PowerModeChanged -= OnPowerMode;
        SystemEvents.TimeChanged -= OnTimeChanged;
        watcher?.Dispose();
        watcher = null;
        foreach (var t in new[] { scanTimer, midnightTimer, liveTimer, peekTimer, welcomeTimer }) t?.Stop();
    }

    // These two arrive on another thread.
    void OnPowerMode(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) dispatcher.BeginInvoke(new Action(OnWake));
    }

    void OnTimeChanged(object? sender, EventArgs e) => dispatcher.BeginInvoke(new Action(OnWake));

    /// <summary>After sleep or a clock change: the day may have rolled over and file events may have been missed.</summary>
    void OnWake()
    {
        if (disposed) return;
        ScheduleMidnight();
        Invalidate();
        if (LiveWanted)
        {
            lock (gate) pendingFull = true;
            RequestScan(true);
        }
        NotifyIfVisible();
    }

    /// <summary>Called on a pool thread by the watcher; null means a full scan is needed.</summary>
    void OnWatcherChange(IReadOnlySet<string>? paths)
    {
        lock (gate)
        {
            if (paths == null) pendingFull = true;
            else foreach (var p in paths) pendingPaths.Add(p);
        }
        dispatcher.BeginInvoke(new Action(() => RequestScan(false)));
    }

    void ConfigureWatcher()
    {
        if (LiveWanted && watcher == null)
        {
            try
            {
                watcher = new LogWatcher(LogScanner.Roots, TimeSpan.FromSeconds(1), OnWatcherChange);
                watcher.Start();
            }
            catch
            {
                watcher?.Dispose();
                watcher = null;
            }
        }
        else if (!LiveWanted && watcher != null)
        {
            watcher.Dispose();
            watcher = null;
        }
    }

    /// <summary>A full re-read, now. Used by the tray menu and when the data source becomes Live.</summary>
    public void Refresh()
    {
        Invalidate();
        if (!LiveWanted)
        {
            NotifyIfVisible();
            return;
        }
        ConfigureWatcher();
        lock (gate) pendingFull = true;
        RequestScan(true);
    }

    void RequestScan(bool now)
    {
        if (!started || disposed || !LiveWanted || scanRunning) return;
        lock (gate)
        {
            if (!pendingFull && pendingPaths.Count == 0) return;
        }
        var wait = now || lastScanEnd == 0 ? 0 : MinScanGap - Seconds(Stopwatch.GetTimestamp() - lastScanEnd);
        if (wait > 0.01)
        {
            scanTimer?.Stop();
            scanTimer = OneShot(TimeSpan.FromSeconds(wait), () => RequestScan(false));
            return;
        }
        _ = RunScan();
    }

    async Task RunScan()
    {
        IReadOnlySet<string>? paths;
        lock (gate)
        {
            paths = pendingFull ? null : new HashSet<string>(pendingPaths);
            pendingFull = false;
            pendingPaths.Clear();
        }
        scanRunning = true;
        Scanning = true;
        NotifyIfVisible();
        ScanResult? result = null;
        try
        {
            result = await scanner.ScanAsync(paths);
        }
        catch
        {
            // Keep what we have; the next file event tries again.
        }
        scanRunning = false;
        Scanning = false;
        lastScanEnd = Stopwatch.GetTimestamp();
        if (disposed) return;
        if (result != null)
        {
            LastScan = DateTime.Now;
            LastScanFiles = result.Files;
            if (result.Changed || records.Count == 0)
            {
                records = result.Records;
                EnsurePricing(records.Select(r => r.Model).ToHashSet());
                Invalidate();
                firstScanDone = true;
                CheckAlerts();
            }
        }
        NotifyIfVisible();
        RequestScan(false);
    }

    void EnsurePricing(HashSet<string> ids)
    {
        static bool Add(Settings s, IEnumerable<string> names)
        {
            var added = false;
            foreach (var id in names.OrderBy(x => x, StringComparer.Ordinal))
            {
                if (s.Models.Any(m => m.Id == id)) continue;
                s.Models.Add(Catalog.Known(id) ?? Catalog.Unknown(id, s.Models.Count));
                added = true;
            }
            return added;
        }
        if (Add(Settings, ids)) Settings.Save();
        Add(Draft, ids);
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

    /// <summary>All rows for the settings' mode and period, most spent first. Not capped.</summary>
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
                return list.OrderByDescending(r => r.Spent).ToList();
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
                return list.OrderByDescending(r => r.Spent).ToList();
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

    // MARK: alerts and peek

    string AlertSignature() => alertState == null
        ? ""
        : alertState.Period + "|" + alertState.Day.Ticks + "|" +
          string.Join(",", alertState.Levels.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value));

    /// <summary>Runs after the numbers changed. Always records levels; shows a peek only when allowed and collapsed.</summary>
    void CheckAlerts()
    {
        // Before the first scan every model reads as zero, which would re-arm alerts that were already shown.
        if (!firstScanDone || Settings.Mode != DataMode.Live) return;
        var before = AlertSignature();
        BudgetAlert? alert;
        try
        {
            alert = BudgetAlerts.Update(ref alertState, AllRows, Settings.Period, DateTime.Now);
        }
        catch
        {
            return;
        }
        if (alert != null || AlertSignature() != before) AlertStore.Save(alertState);
        if (alert == null || !Settings.Alerts || CurrentPhase != Phase.Collapsed) return;

        var row = AllRows.FirstOrDefault(r => r.Id == alert.Id);
        var sym = Settings.Symbol;
        var when = Settings.Period == Period.Today ? "today" : "in the " + Settings.Period.Title().ToLowerInvariant();
        var detail = row == null ? "" : $"{Fmt.Money(row.Spent, sym)} of {Fmt.Money(row.Budget, sym)} {when}";
        ShowPeek(new PeekInfo($"{alert.Name} passed {alert.Level}% of its budget", detail, alert.Icon, alert.ColorIndex, false));
    }

    void ArmWelcome()
    {
        if (!started || disposed || Settings.Welcomed) return;
        welcomeTimer?.Stop();
        welcomeTimer = OneShot(TimeSpan.FromSeconds(1.5), ShowWelcome);
    }

    /// <summary>Shown once. If something else is on screen it waits for the next time the sidebar closes.</summary>
    void ShowWelcome()
    {
        if (Settings.Welcomed || !Settings.Alerts || CurrentPhase != Phase.Collapsed || Peek != null) return;
        Settings.Welcomed = true;
        Draft.Welcomed = true;
        Settings.Save();
        ShowPeek(new PeekInfo("Your token spend lives here", "Move the pointer to this edge to open it", "asterisk", 0, true));
    }

    void ShowPeek(PeekInfo info)
    {
        Peek = info;
        peekHovered = false;
        peekTimer?.Stop();
        peekTimer = OneShot(TimeSpan.FromSeconds(PeekSeconds), PeekExpired);
        Notify();
    }

    void PeekExpired()
    {
        if (Peek == null) return;
        if (peekHovered)
        {
            peekTimer = OneShot(TimeSpan.FromSeconds(1.5), PeekExpired);
            return;
        }
        HidePeek();
    }

    void HidePeek()
    {
        peekTimer?.Stop();
        peekTimer = null;
        peekHovered = false;
        if (Peek == null) return;
        Peek = null;
        Notify();
    }

    // MARK: actions

    void SetPhase(Phase p)
    {
        CurrentPhase = p;
        if (p != Phase.Collapsed) HidePeek();
        else ArmWelcome();
        if (p != Phase.Sidebar) HeaderHot = false;
    }

    /// <summary>Back to the sidebar when it was held open, otherwise collapsed.</summary>
    Phase Home => Held ? Phase.Sidebar : Phase.Collapsed;

    public void OpenSettings()
    {
        Draft = Settings.Clone();
        SettingsTab = Tab.Sidebar;
        Hovered = null;
        SetPhase(Phase.Settings);
        ConfigureWatcher();
        DraftReplaced?.Invoke();
        Notify();
        if (Draft.Mode == DataMode.Live && records.Count == 0) Refresh();
    }

    public void CloseSettings()
    {
        Draft = Settings.Clone();
        ConfigureWatcher();
        SetPhase(Home);
        Pinned = null;
        Notify();
    }

    public void OpenInsights()
    {
        Draft = Settings.Clone();
        Hovered = null;
        SetPhase(Phase.Insights);
        Notify();
    }

    public void CloseInsights()
    {
        SetPhase(Home);
        Pinned = null;
        Notify();
    }

    public void OpenSidebar()
    {
        Hovered = null;
        SetPhase(Phase.Sidebar);
        lastInside = Stopwatch.GetTimestamp();
        Notify();
    }

    /// <summary>The Insights period pills write the setting straight away.</summary>
    public void SetPeriod(Period p)
    {
        if (Settings.Period == p) return;
        Settings.Period = p;
        Draft.Period = p;
        Settings.Save();
        Invalidate();
        CheckAlerts();
        Notify();
    }

    public void SaveChanges()
    {
        var modeChanged = Draft.Mode != Settings.Mode;
        Settings = Draft.Clone();
        Settings.Save();
        Invalidate();
        ConfigureWatcher();
        Notify();
        if (modeChanged && Settings.Mode == DataMode.Live) Refresh();
    }

    public void TogglePin(string id)
    {
        Pinned = Pinned == id ? null : id;
        Notify();
    }

    /// <summary>The shortcut: hold the sidebar open, or close everything.</summary>
    public void ToggleHeld()
    {
        switch (CurrentPhase)
        {
            case Phase.Collapsed:
                Held = true;
                OpenSidebar();
                break;
            case Phase.Sidebar when !Held:
                Held = true;
                Notify();
                break;
            default:
                Held = false;
                Hovered = null;
                Pinned = null;
                if (CurrentPhase == Phase.Settings) Draft = Settings.Clone();
                SetPhase(Phase.Collapsed);
                Notify();
                break;
        }
    }

    /// <summary>Esc or an outside click while held. A pinned model keeps the sidebar open as before.</summary>
    public void EndHold()
    {
        if (!Held) return;
        Held = false;
        if (CurrentPhase != Phase.Sidebar) return;
        Hovered = null;
        if (Pinned == null) SetPhase(Phase.Collapsed);
        Notify();
    }

    void PeekClicked()
    {
        var welcome = Peek?.Welcome ?? true;
        HidePeek();
        if (welcome) OpenSidebar();
        else OpenInsights();
    }

    /// <summary>A click in window coordinates. Returns true when it hit something.</summary>
    public bool Click(Point p)
    {
        var shown = Layout;
        switch (CurrentPhase)
        {
            case Phase.Collapsed:
                if (Peek != null && shown.PeekRect.Contains(p)) { PeekClicked(); return true; }
                return false;
            case Phase.Sidebar:
                if (ShownIndex is int i)
                {
                    if (Layout.Inflate(shown.PinRect(i), 4, 4).Contains(p)) { TogglePin(Rows[i].Id); return true; }
                    if (shown.CardRect(i).Contains(p) && p.X < shown.SidebarRect.Left) return true;
                }
                if (shown.HeaderRect.Contains(p)) { OpenInsights(); return true; }
                for (var k = 0; k < Math.Min(Rows.Count, Layout.MaxRows); k++)
                {
                    if (shown.RowRect(k).Contains(p)) { TogglePin(Rows[k].Id); return true; }
                }
                if (shown.GearRect(0).Contains(p)) { OpenSettings(); return true; }
                return false;
            case Phase.Settings:
                if (shown.GearRect(Layout.SettingsH).Contains(p)) { CloseSettings(); return true; }
                return false;
            default:
                if (shown.GearRect(InsightsPanel.PanelH).Contains(p)) { CloseInsights(); return true; }
                return false;
        }
    }

    // MARK: mouse

    public readonly record struct MouseResult(bool Interactive, double? Recheck = null);

    static double Seconds(long ticks) => (double)ticks / Stopwatch.Frequency;

    /// <summary>Called on pointer movement with the position in window coordinates (DIPs).</summary>
    public MouseResult HandleMouse(Point p)
    {
        var now = Stopwatch.GetTimestamp();
        if (CurrentPhase == Phase.Collapsed)
        {
            // Nothing here depends on the rows, so collapsed pointer moves never compute them.
            var tab = new Layout(0);
            if (Peek != null && tab.PeekRect.Contains(p))
            {
                peekHovered = true;
                return new MouseResult(true);
            }
            peekHovered = false;
            var zone = new Rect(Layout.W - 26, tab.TabRect.Top - 18, 26, tab.TabRect.Height + 36);
            if (zone.Contains(p))
            {
                hoverStart ??= now;
                var waited = Seconds(now - hoverStart.Value);
                if (waited >= 0.06)
                {
                    hoverStart = null;
                    lastInside = now;
                    SetPhase(Phase.Sidebar);
                    Notify();
                    return new MouseResult(true);
                }
                return new MouseResult(true, 0.06 - waited + 0.001);
            }
            hoverStart = null;
            return new MouseResult(false);
        }

        var L = Layout;
        switch (CurrentPhase)
        {
            case Phase.Sidebar:
            {
                var gear = L.GearRect(0);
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
                var changed = false;
                var header = inside && !inCard && L.HeaderRect.Contains(p);
                if (header != HeaderHot) { HeaderHot = header; changed = true; }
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
                        else if (Layout.Inflate(gear, 8, 8).Contains(p) || p.Y < L.RowRect(0).Top) hit = null;
                    }
                }
                else
                {
                    hit = null;
                }
                if (hit != Hovered) { Hovered = hit; changed = true; }
                if (Held)
                {
                    // Held open: leaving the sidebar does not close it, and the window stays out of the way.
                    if (changed) Notify();
                    return new MouseResult(inside);
                }
                var since = Seconds(now - lastInside);
                if (!inside && Pinned == null && since < 0.35)
                {
                    if (changed) Notify();
                    return new MouseResult(false, 0.35 - since + 0.001);
                }
                if (!inside && Pinned == null)
                {
                    Hovered = null;
                    SetPhase(Phase.Collapsed);
                    changed = true;
                }
                if (changed) Notify();
                return new MouseResult(inside);
            }

            case Phase.Settings:
            {
                var active = Layout.Inflate(Layout.Union(L.SettingsRect, L.GearRect(Layout.SettingsH)), 4, 4);
                return new MouseResult(active.Contains(p));
            }

            default:
            {
                var active = Layout.Inflate(Layout.Union(L.InsightsRect, L.GearRect(InsightsPanel.PanelH)), 4, 4);
                return new MouseResult(active.Contains(p));
            }
        }
    }
}
