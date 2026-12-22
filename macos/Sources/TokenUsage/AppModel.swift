import AppKit
import SwiftUI
import QuartzCore

struct UsageRow: Identifiable, Equatable {
    let id: String
    let name: String
    let icon: String
    let colorIndex: Int
    let usage: ModelUsage
    /// Display currency.
    let spent: Double
    let budget: Double
    /// Effective USD/MTok rates used for the estimate.
    let rates: Rates
    let requests: Int

    var left: Double { budget - spent }
    var fraction: Double { budget > 0 ? spent / budget : 0 }
    var hasRates: Bool { !rates.isZero }
}

/// Geometry shared by the views and the mouse hit-testing. Origin is the panel's top-left.
struct Layout {
    static let W: CGFloat = 470
    static let H: CGFloat = 720
    static let tabCY: CGFloat = 330
    static let tabW: CGFloat = 14
    static let tabH: CGFloat = 58
    static let sidebarW: CGFloat = 78
    static let headerH: CGFloat = 44
    static let rowH: CGFloat = 74
    static let rowGap: CGFloat = 6
    static let padV: CGFloat = 16
    static let gearD: CGFloat = 42
    static let cardW: CGFloat = 252
    static let cardH: CGFloat = 138
    /// Card without bars and forecast.
    static let cardHShort: CGFloat = 88
    static let cardOverlap: CGFloat = 22
    /// Rounded corners of the sidebar, and the concave corners where the card joins it.
    static let cornerR: CGFloat = 24
    static let joinR: CGFloat = 14
    /// Settings and Insights share one width and sit above the gear.
    static let panelW: CGFloat = 372
    static let settingsH: CGFloat = 632
    static let insightsH: CGFloat = InsightsPanel.size.height
    static let peekW: CGFloat = 236
    static let peekH: CGFloat = 64
    static let maxRows = 6

    let n: Int

    var sidebarH: CGFloat {
        Layout.padV * 2 + Layout.headerH + (n == 0 ? 64 : CGFloat(n) * Layout.rowH + CGFloat(n - 1) * Layout.rowGap)
    }
    var sidebarRect: CGRect {
        CGRect(x: Layout.W - Layout.sidebarW, y: Layout.tabCY - sidebarH / 2, width: Layout.sidebarW, height: sidebarH)
    }
    var tabRect: CGRect {
        CGRect(x: Layout.W - Layout.tabW, y: Layout.tabCY - Layout.tabH / 2, width: Layout.tabW, height: Layout.tabH)
    }
    var peekRect: CGRect {
        CGRect(x: Layout.W - Layout.peekW, y: Layout.tabCY - Layout.peekH / 2, width: Layout.peekW, height: Layout.peekH)
    }
    /// The total-spend header, the Insights button.
    var headerRect: CGRect {
        CGRect(x: Layout.W - Layout.sidebarW, y: sidebarRect.minY + Layout.padV, width: Layout.sidebarW, height: Layout.headerH)
    }
    func rowRect(_ i: Int) -> CGRect {
        CGRect(x: Layout.W - Layout.sidebarW,
               y: headerRect.maxY + CGFloat(i) * (Layout.rowH + Layout.rowGap),
               width: Layout.sidebarW, height: Layout.rowH)
    }
    /// Centred on its ring. Near an end of the sidebar it either lines up with that end or stays clear of the rounded corner.
    func cardRect(_ i: Int, height: CGFloat = Layout.cardH) -> CGRect {
        let bar = sidebarRect
        let clear = Layout.cornerR + Layout.joinR
        func snap(_ d: CGFloat) -> CGFloat { d >= clear ? d : (d < clear / 2 ? 0 : clear) }
        let ideal = rowRect(i).midY - height / 2
        var top = bar.minY + snap(ideal - bar.minY)
        var bottom = top + height
        if bar.maxY - bottom < clear {
            bottom = bar.maxY - snap(bar.maxY - (ideal + height))
            top = bottom - height
            if top - bar.minY < clear { top = bar.minY }
        }
        return CGRect(x: bar.minX - Layout.cardW + Layout.cardOverlap, y: top, width: Layout.cardW, height: bottom - top)
    }
    /// With `panel` (the height of Settings or Insights) the gear sits below that panel, never above its usual place.
    func gearCenter(panel: CGFloat?) -> CGPoint {
        var y = sidebarRect.maxY + 16 + Layout.gearD / 2
        if let h = panel { y = max(y, 20 + h + 12 + Layout.gearD / 2) }
        return CGPoint(x: Layout.W - Layout.sidebarW / 2, y: y)
    }
    func gearRect(panel: CGFloat?) -> CGRect {
        let c = gearCenter(panel: panel)
        return CGRect(x: c.x - Layout.gearD / 2, y: c.y - Layout.gearD / 2, width: Layout.gearD, height: Layout.gearD)
    }
    func panelRect(height: CGFloat) -> CGRect {
        let g = gearCenter(panel: height)
        let right = g.x - 12
        let bottom = g.y - 12
        return CGRect(x: right - Layout.panelW, y: bottom - height, width: Layout.panelW, height: height)
    }
}

/// A small card that slides out of the collapsed tab.
struct Peek: Equatable {
    var title: String
    var detail: String
    var icon: String
    /// Ring colour of the model the alert is about; nil for the welcome card.
    var colorIndex: Int?
    var opensInsights: Bool
}

@MainActor
final class AppModel: ObservableObject {
    enum Phase { case collapsed, sidebar, settings, insights }
    enum SettingsTab { case sidebar, costs }

    @Published var phase: Phase = .collapsed {
        didSet {
            if phase != .collapsed, peek != nil { peek = nil; peekQueue.removeAll(); peekTimer?.invalidate(); peekHovered = false }
        }
    }
    /// Opened by the shortcut or a peek: stays open without the pointer.
    @Published var held = false
    @Published var settingsTab: SettingsTab = .sidebar
    @Published var hovered: String?
    @Published var headerHovered = false
    @Published var pinned: String?
    @Published private(set) var settings: Settings
    @Published var draft: Settings
    /// At most the six the sidebar has room for.
    @Published private(set) var rows: [UsageRow] = []
    /// Spend over every model, for the header.
    @Published private(set) var total: Double = 0
    /// Models whose newest record is under three minutes old.
    @Published private(set) var live: Set<String> = []
    /// Counts new-token arrivals per model; a ring pulses once when its count changes.
    @Published private(set) var pulses: [String: Int] = [:]
    @Published var peek: Peek?
    /// The shortcut could not be registered.
    @Published var hotkeyConflict = false
    /// Bumped when data changed while something may be showing insights, so views redraw.
    @Published private(set) var insightsRev = 0
    /// Not published: views read derived rows, and `lastScan` changes alongside it.
    private(set) var records: [UsageRecord] = [] {
        didSet { dataVersion &+= 1; rowsMemo.removeAll(); editableMemo = nil; insightsMemo = nil }
    }
    private var dataVersion = 0
    private var rowsMemo: [(MemoKey, [UsageRow])] = []
    private var editableMemo: (MemoKey, [String])?
    private var insightsMemo: (InsightsKey, Insights)?
    @Published private(set) var scanning = false
    @Published private(set) var lastScan: Date?
    @Published private(set) var lastScanFiles = 0
    @Published var showUsageDetails = false
    @Published var showEditRates = false

    /// Snapshots only: Manual mode gets the made-up history too.
    var sampleHistory = false
    /// Snapshots never touch real settings.
    private let persistsAlerts: Bool

    private let scanner = LogScanner()
    private var watcher: LogWatcher?
    private var scanInFlight = false
    private var pendingFull = false
    private var pendingPaths = Set<String>()
    private var midnightTimer: Timer?
    private var liveTimer: Timer?
    private var peekTimer: Timer?
    private var peekQueue: [Peek] = []
    private var peekHovered = false
    private var lastSeen: [String: Date] = [:]
    private var hasIngested = false
    private var alertState: AlertState?
    private var hoverStart: CFTimeInterval?
    private var lastInside: CFTimeInterval = 0

    private static let liveWindow: TimeInterval = 180
    private static let alertKey = "alerts.v1"

    /// Open, close and layout changes.
    static var spring: Animation { Motion.pick(.spring(response: 0.36, dampingFraction: 0.86)) }
    /// Hover feedback: quick, no overshoot, and retargets cleanly when the pointer moves on mid-animation.
    static var hoverSpring: Animation { Motion.pick(.interactiveSpring(response: 0.26, dampingFraction: 0.9, blendDuration: 0.12)) }

    private struct MemoKey: Equatable {
        let version: Int
        let settings: Settings
        let day: Date
    }

    private struct InsightsKey: Equatable {
        let version: Int
        let settings: Settings
        /// Five-minute bucket, so "last hour" and the current hour bar stay fresh without a timer.
        let bucket: Int
        let sample: Bool
    }

    private func memoKey(_ s: Settings) -> MemoKey {
        MemoKey(version: dataVersion, settings: s, day: Calendar.current.startOfDay(for: Date()))
    }

    init() {
        let snapshot = ProcessInfo.processInfo.environment["TOKENUSAGE_SNAPSHOT"] != nil
        persistsAlerts = !snapshot
        let s = Settings.load()
        settings = s
        draft = s
        if persistsAlerts, let data = UserDefaults.standard.data(forKey: Self.alertKey) {
            alertState = try? JSONDecoder().decode(AlertState.self, from: data)
        }
        recompute()
    }

    var layout: Layout { Layout(n: rows.count) }

    var shownModel: String? { hovered ?? pinned }

    var shownIndex: Int? {
        guard let id = shownModel else { return nil }
        return rows.firstIndex { $0.id == id }
    }

    /// Under the header total.
    var periodLabel: String {
        switch settings.period {
        case .today: return "Today"
        case .week: return "7 days"
        case .month: return "30 days"
        }
    }

    // MARK: data

    func start() {
        requestScan(paths: nil)
        scheduleMidnight()
        watcher = LogWatcher(roots: LogScanner.roots, latency: 5) { [weak self] paths in
            Task { @MainActor in self?.requestScan(paths: paths) }
        }
        watcher?.start()

        let nc = NotificationCenter.default
        for name in [Notification.Name.NSCalendarDayChanged, .NSSystemClockDidChange, .NSSystemTimeZoneDidChange] {
            nc.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.clockChanged() }
            }
        }
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.didWakeNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated {
                self?.clockChanged()
                self?.requestScan(paths: nil)
            }
        }
        if !settings.welcomed && persistsAlerts {
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { [weak self] in
                MainActor.assumeIsolated { self?.showWelcome() }
            }
        }
    }

    private func clockChanged() {
        insightsMemo = nil
        rowsMemo.removeAll()
        scheduleMidnight()
        withAnimation(AppModel.spring) { recompute() }
        if phase != .collapsed { insightsRev &+= 1 }
    }

    /// One-shot timer for the next day boundary; the period rolls over without polling.
    private func scheduleMidnight() {
        midnightTimer?.invalidate()
        let cal = Calendar.current
        guard let next = cal.nextDate(after: Date(), matching: DateComponents(hour: 0, minute: 0, second: 0),
                                      matchingPolicy: .nextTime) else { return }
        let t = Timer(fire: next.addingTimeInterval(1), interval: 0, repeats: false) { [weak self] _ in
            MainActor.assumeIsolated { self?.clockChanged() }
        }
        t.tolerance = 1
        RunLoop.main.add(t, forMode: .common)
        midnightTimer = t
    }

    var liveWanted: Bool { settings.mode == .live || draft.mode == .live }

    /// nil asks for a full scan. Events that arrive during a scan are merged and run right after it.
    func requestScan(paths: Set<String>?) {
        guard liveWanted else { return }
        if let paths { pendingPaths.formUnion(paths) } else { pendingFull = true }
        guard !scanInFlight else { return }
        runScan()
    }

    func refresh() { requestScan(paths: nil) }

    private func runScan() {
        let full = pendingFull
        let paths = pendingPaths
        pendingFull = false
        pendingPaths = []
        guard full || !paths.isEmpty else { return }
        scanInFlight = true
        if full { scanning = true }
        scanner.scan(paths: full ? nil : paths, partial: { [weak self] early in
            Task { @MainActor in
                // Numbers so far, on the first scan only. `hasIngested` stays false, which keeps alerts quiet until the totals are complete.
                guard let self, self.scanInFlight, !self.hasIngested else { return }
                self.records = early.records
                self.ensurePricing(for: Set(early.records.map(\.model)))
                withAnimation(AppModel.spring) { self.recompute() }
                if self.phase != .collapsed { self.insightsRev &+= 1 }
            }
        }) { [weak self] result in
            Task { @MainActor in
                guard let self else { return }
                self.scanInFlight = false
                if full { self.scanning = false }
                self.lastScan = Date()
                if self.lastScanFiles != result.files { self.lastScanFiles = result.files }
                if result.changed || self.records.isEmpty {
                    self.records = result.records
                    self.ingest(result.records)
                    self.ensurePricing(for: Set(result.records.map(\.model)))
                    withAnimation(AppModel.spring) { self.recompute() }
                    if self.phase != .collapsed { self.insightsRev &+= 1 }
                } else if full {
                    self.recompute()
                }
                if self.pendingFull || !self.pendingPaths.isEmpty { self.runScan() }
            }
        }
    }

    /// Finds the models active in the last three minutes and which of them just received tokens.
    private func ingest(_ recs: [UsageRecord]) {
        let now = Date()
        let cutoff = now.addingTimeInterval(-Self.liveWindow)
        var recent: [String: Date] = [:]
        for r in recs where r.date > cutoff {
            if let d = recent[r.model], d >= r.date { continue }
            recent[r.model] = r.date
        }
        if hasIngested {
            for (id, d) in recent where d > (lastSeen[id] ?? .distantPast) { pulses[id, default: 0] += 1 }
        }
        hasIngested = true
        lastSeen = recent
    }

    /// Live models, and a one-shot timer for the moment the first of them goes quiet.
    private func refreshLive() {
        var ids = Set<String>()
        var expiry: Date?
        switch settings.mode {
        case .demo:
            if let first = rows.first { ids = [first.id] }
        case .manual:
            break
        case .live:
            let now = Date()
            for (id, d) in lastSeen where now.timeIntervalSince(d) < Self.liveWindow {
                ids.insert(id)
                let e = d.addingTimeInterval(Self.liveWindow)
                if expiry == nil || e < expiry! { expiry = e }
            }
        }
        if ids != live { live = ids }
        liveTimer?.invalidate()
        liveTimer = nil
        if let expiry {
            let t = Timer(fire: expiry.addingTimeInterval(0.5), interval: 0, repeats: false) { [weak self] _ in
                MainActor.assumeIsolated { self?.liveExpired() }
            }
            t.tolerance = 0.5
            RunLoop.main.add(t, forMode: .common)
            liveTimer = t
        }
    }

    private func liveExpired() {
        withAnimation(AppModel.spring) { refreshLive() }
    }

    /// Snapshots: marks models live without any log.
    func simulateLive(_ ids: Set<String>) {
        live = ids
        liveTimer?.invalidate()
    }

    func simulatePulse(_ id: String) { pulses[id, default: 0] += 1 }

    private func ensurePricing(for ids: Set<String>) {
        func add(to s: inout Settings) {
            for id in ids.sorted() where !s.models.contains(where: { $0.id == id }) {
                s.models.append(Catalog.known(id) ?? Catalog.unknown(id, colorIndex: s.models.count))
            }
        }
        var s = settings
        add(to: &s)
        if s != settings {
            settings = s
            settings.save()
        }
        add(to: &draft)
    }

    var requestCount: Int { records.count }

    /// Publishes only real changes, so a scan that found nothing new does not redraw the views.
    func recompute() {
        let all = allRows(for: settings)
        let new = Array(all.prefix(Layout.maxRows))
        if new != rows { rows = new }
        let sum = all.reduce(0) { $0 + $1.spent }
        if sum != total { total = sum }
        if let p = pinned, !rows.contains(where: { $0.id == p }) { pinned = nil }
        refreshLive()
        evaluateAlerts(all)
    }

    // MARK: alerts and peek

    private func evaluateAlerts(_ all: [UsageRow]) {
        // Before the first scan the rows are empty; recording that would make every old crossing look new.
        guard settings.mode == .live, hasIngested else { return }
        let before = alertState
        let alert = Alerts.update(&alertState, rows: all, period: settings.period)
        if alertState != before, persistsAlerts, let data = try? JSONEncoder().encode(alertState) {
            UserDefaults.standard.set(data, forKey: Self.alertKey)
        }
        guard let alert, settings.alerts, phase == .collapsed, let row = all.first(where: { $0.id == alert.id }) else { return }
        let name = row.name.hasPrefix("Claude ") ? String(row.name.dropFirst(7)) : row.name
        let title = alert.level >= 100 ? "\(name) went over its budget" : "\(name) passed \(alert.level)% of its budget"
        let span: String
        switch settings.period {
        case .today: span = "today"
        case .week: span = "in 7 days"
        case .month: span = "in 30 days"
        }
        let sym = settings.symbol
        showPeek(Peek(title: title, detail: "\(Fmt.moneyShort(row.spent, sym)) of \(Fmt.moneyShort(row.budget, sym)) \(span)",
                      icon: row.icon, colorIndex: row.colorIndex, opensInsights: true))
    }

    private func showWelcome() {
        guard !settings.welcomed, settings.alerts, phase == .collapsed else { return }
        settings.welcomed = true
        draft.welcomed = true
        settings.save()
        showPeek(Peek(title: "Your token spend lives here", detail: "Point here to open it",
                      icon: "chart.bar.fill", colorIndex: nil, opensInsights: false))
    }

    /// One at a time; the next waits for the current one to leave.
    func showPeek(_ p: Peek) {
        guard phase == .collapsed else { return }
        if peek != nil {
            if peek != p, !peekQueue.contains(p) { peekQueue.append(p) }
            return
        }
        withAnimation(AppModel.spring) { peek = p }
        schedulePeekHide(after: 6)
    }

    private func schedulePeekHide(after delay: TimeInterval) {
        peekTimer?.invalidate()
        let t = Timer(timeInterval: delay, repeats: false) { [weak self] _ in
            MainActor.assumeIsolated { self?.hidePeek() }
        }
        RunLoop.main.add(t, forMode: .common)
        peekTimer = t
    }

    func hidePeek() {
        peekTimer?.invalidate()
        peekHovered = false
        withAnimation(AppModel.spring) { peek = nil }
        guard !peekQueue.isEmpty else { return }
        let t = Timer(timeInterval: 0.6, repeats: false) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self, !self.peekQueue.isEmpty else { return }
                self.showPeek(self.peekQueue.removeFirst())
            }
        }
        RunLoop.main.add(t, forMode: .common)
        peekTimer = t
    }

    func activatePeek() {
        guard let p = peek else { return }
        peekQueue.removeAll()
        if p.opensInsights { openInsights() } else { openSidebarHeld() }
    }

    // MARK: derived data

    func usageByModel(_ s: Settings, since start: Date) -> [String: ModelUsage] {
        let thresholds = Dictionary(s.models.map { ($0.id, $0.longThreshold) }, uniquingKeysWith: { a, _ in a })
        var out: [String: ModelUsage] = [:]
        for r in records where r.date >= start {
            var u = out[r.model] ?? ModelUsage()
            if let t = thresholds[r.model] ?? nil, r.tokens.prompt > t {
                u.long += r.tokens
            } else {
                u.standard += r.tokens
            }
            u.requests += 1
            out[r.model] = u
        }
        return out
    }

    /// The sidebar's rows: the top six.
    func rows(for s: Settings) -> [UsageRow] { Array(allRows(for: s).prefix(Layout.maxRows)) }

    /// Every model with usage, highest spend first. Memoized: the settings views call this on every render.
    func allRows(for s: Settings) -> [UsageRow] {
        let key = memoKey(s)
        if let hit = rowsMemo.first(where: { $0.0 == key }) { return hit.1 }
        let out = computeRows(s)
        if rowsMemo.count >= 4 { rowsMemo.removeFirst() }
        rowsMemo.append((key, out))
        return out
    }

    /// Everything Insights and the hover card show. Computed on first use after a change, not on every scan.
    func insights(for s: Settings) -> Insights {
        let key = InsightsKey(version: dataVersion, settings: s,
                              bucket: Int(Date().timeIntervalSince1970 / 300), sample: sampleHistory)
        if let m = insightsMemo, m.0 == key { return m.1 }
        let value: Insights
        switch s.mode {
        case .live:
            value = Analytics.insights(records: records, settings: s)
        case .demo:
            value = Analytics.spread(rows: allRows(for: s), period: s.period)
        case .manual:
            value = sampleHistory ? Analytics.spread(rows: allRows(for: s), period: s.period)
                                  : Analytics.flat(rows: allRows(for: s), period: s.period)
        }
        insightsMemo = (key, value)
        return value
    }

    private func computeRows(_ s: Settings) -> [UsageRow] {
        let days = Double(s.period.days)
        switch s.mode {
        case .demo:
            return s.demoModels.enumerated().map { i, m in
                let tokens = (Catalog.demoTokens[m.id] ?? TokenBucket()).scaled(Catalog.demoFactor(i, s.period))
                let usage = ModelUsage(standard: tokens, requests: Int(tokens.total / 9_000))
                return UsageRow(id: m.id, name: m.name, icon: m.icon, colorIndex: m.colorIndex, usage: usage,
                                spent: m.cost(usage, multiplier: s.demoMultiplier),
                                budget: m.monthlyBudget * days / 30,
                                rates: m.rates.scaled(s.demoMultiplier), requests: usage.requests)
            }
        case .manual:
            let list: [UsageRow] = s.models.filter(\.visible).compactMap { m in
                let tokens = s.manualTokens[m.id] ?? TokenBucket()
                guard tokens.total > 0 else { return nil }
                let usage = ModelUsage(standard: tokens, requests: sampleHistory ? Int(tokens.total / 90_000) : 0)
                return row(m, usage, s, days: days)
            }
            return list.sorted { $0.spent > $1.spent }
        case .live:
            let usage = usageByModel(s, since: s.period.start())
            var list: [UsageRow] = s.models.filter(\.visible).compactMap { m in
                guard let u = usage[m.id], u.total.total > 0 else { return nil }
                return row(m, u, s, days: days)
            }
            if list.isEmpty {
                // Nothing yet in this period: show the models used recently at 0%.
                let recent = usageByModel(s, since: Period.month.start())
                list = s.models.filter { $0.visible && recent[$0.id] != nil }
                    .sorted { $0.cost(recent[$0.id]!) > $1.cost(recent[$1.id]!) }
                    .prefix(3)
                    .map { row($0, ModelUsage(), s, days: days) }
            }
            return list.sorted { $0.spent > $1.spent }
        }
    }

    private func row(_ m: ModelPricing, _ u: ModelUsage, _ s: Settings, days: Double) -> UsageRow {
        UsageRow(id: m.id, name: m.name, icon: m.icon, colorIndex: m.colorIndex, usage: u,
                 spent: m.cost(u) * s.rate, budget: m.monthlyBudget * days / 30 * s.rate,
                 rates: m.rates, requests: u.requests)
    }

    /// Models whose rates can be edited for the draft's mode.
    func editableModelIDs(_ s: Settings) -> [String] {
        switch s.mode {
        case .demo:
            return s.demoModels.map(\.id)
        case .manual:
            return s.models.map(\.id)
        case .live:
            let key = memoKey(s)
            if let m = editableMemo, m.0 == key { return m.1 }
            let recent = usageByModel(s, since: Period.month.start())
            let used = s.models.filter { recent[$0.id] != nil }
                .sorted { $0.cost(recent[$0.id]!) > $1.cost(recent[$1.id]!) }
                .map(\.id)
            let out = used.isEmpty ? s.models.map(\.id) : used
            editableMemo = (key, out)
            return out
        }
    }

    // MARK: actions

    /// Whether the panel must be key to get Esc.
    var wantsKey: Bool { held || phase == .settings || phase == .insights }

    func openSettings() {
        draft = settings
        settingsTab = .sidebar
        hovered = nil
        headerHovered = false
        held = false
        withAnimation(AppModel.spring) { phase = .settings }
        if draft.mode == .live, records.isEmpty { refresh() }
    }

    func openInsights() {
        hovered = nil
        headerHovered = false
        held = false
        NSApp.keyWindow?.makeFirstResponder(nil)
        draft = settings
        withAnimation(AppModel.spring) { phase = .insights }
        if settings.mode == .live, records.isEmpty { refresh() }
    }

    func openSidebarHeld() {
        hidePeek()
        held = true
        withAnimation(AppModel.spring) { phase = .sidebar }
    }

    /// Back to the collapsed tab from any state.
    func collapse() {
        draft = settings
        NSApp.keyWindow?.makeFirstResponder(nil)
        withAnimation(AppModel.spring) {
            phase = .collapsed
            held = false
            hovered = nil
            headerHovered = false
            pinned = nil
        }
    }

    func closeSettings() { collapse() }
    func closeInsights() { collapse() }

    func saveChanges() {
        // A number still being typed commits when the field gives up focus.
        NSApp.keyWindow?.makeFirstResponder(nil)
        let modeChanged = draft.mode != settings.mode
        settings = draft
        settings.save()
        withAnimation(AppModel.spring) { recompute() }
        if modeChanged && settings.mode == .live { refresh() }
    }

    /// Period pills in Insights: applies at once, no Save.
    func setPeriod(_ p: Period) {
        guard p != settings.period else { return }
        settings.period = p
        draft.period = p
        settings.save()
        withAnimation(AppModel.spring) { recompute() }
    }

    func togglePin(_ id: String) {
        withAnimation(AppModel.hoverSpring) { pinned = (pinned == id) ? nil : id }
    }

    /// Esc.
    func escape() {
        switch phase {
        case .settings, .insights: collapse()
        case .sidebar: if held { collapse() }
        case .collapsed: break
        }
    }

    /// A click anywhere outside the widget.
    func outsideClick() {
        switch phase {
        case .insights: collapse()
        case .sidebar: if held { collapse() }
        case .settings, .collapsed: break
        }
    }

    /// The global shortcut.
    func shortcutPressed() {
        switch phase {
        case .collapsed: openSidebarHeld()
        case .sidebar:
            if held { collapse() } else { held = true }
        case .settings, .insights: collapse()
        }
    }

    // MARK: mouse

    struct MouseResult {
        /// Whether the panel should take mouse events.
        var interactive: Bool
        /// Seconds after which to evaluate again even if the mouse stays still (hover-open and leave delays).
        var recheck: TimeInterval?
    }

    /// Called on mouse movement with the position in panel coordinates.
    func handleMouse(_ p: CGPoint) -> MouseResult {
        let L = layout
        let now = CACurrentMediaTime()
        switch phase {
        case .collapsed:
            let zone = CGRect(x: Layout.W - 26, y: L.tabRect.minY - 18, width: 26, height: L.tabRect.height + 36)
            if zone.contains(p) {
                if hoverStart == nil { hoverStart = now }
                let waited = now - (hoverStart ?? now)
                if waited >= 0.06 {
                    hoverStart = nil
                    lastInside = now
                    withAnimation(AppModel.spring) { phase = .sidebar }
                    return MouseResult(interactive: true)
                }
                return MouseResult(interactive: true, recheck: 0.06 - waited + 0.001)
            }
            hoverStart = nil
            if peek != nil {
                let over = L.peekRect.contains(p)
                if over != peekHovered {
                    peekHovered = over
                    if over { peekTimer?.invalidate() } else { schedulePeekHide(after: 2.5) }
                }
                return MouseResult(interactive: over)
            }
            return MouseResult(interactive: false)

        case .sidebar:
            let gear = L.gearRect(panel: nil)
            var active = L.sidebarRect.insetBy(dx: -8, dy: -14).union(gear.insetBy(dx: -8, dy: -8))
            var hit: String? = hovered
            var inCard = false
            if let i = shownIndex {
                let c = L.cardRect(i, height: cardHeight(for: rows[i]))
                active = active.union(c.insetBy(dx: -6, dy: -6))
                inCard = c.contains(p) && p.x < L.sidebarRect.minX
            }
            // Mouse x is clamped to the screen edge, so treat the far right column as part of the sidebar.
            let inside = active.contains(p) || (p.x >= Layout.W - 2 && p.y > L.sidebarRect.minY && p.y < gear.maxY)
            var overHeader = false
            if inside {
                lastInside = now
                if !inCard {
                    overHeader = p.x >= L.headerRect.minX && p.y >= L.sidebarRect.minY && p.y < L.headerRect.maxY
                    if overHeader {
                        hit = nil
                    } else if let i = (0..<rows.count).first(where: {
                        L.rowRect($0).insetBy(dx: 0, dy: -Layout.rowGap / 2).contains(p)
                    }) {
                        hit = rows[i].id
                    } else if gear.insetBy(dx: -8, dy: -8).contains(p) || p.y < L.sidebarRect.minY + 4 {
                        hit = nil
                    }
                } else {
                    overHeader = false
                }
            } else {
                hit = nil
            }
            if hit != hovered || overHeader != headerHovered {
                withAnimation(AppModel.hoverSpring) {
                    hovered = hit
                    headerHovered = overHeader
                }
            }
            if !inside && pinned == nil && !held && now - lastInside < 0.35 {
                return MouseResult(interactive: false, recheck: 0.35 - (now - lastInside) + 0.001)
            }
            if !inside && pinned == nil && !held {
                withAnimation(AppModel.spring) {
                    hovered = nil
                    headerHovered = false
                    phase = .collapsed
                }
            }
            return MouseResult(interactive: inside)

        case .settings:
            let active = L.panelRect(height: Layout.settingsH).union(L.gearRect(panel: Layout.settingsH)).insetBy(dx: -4, dy: -4)
            return MouseResult(interactive: active.contains(p))

        case .insights:
            let h = Layout.insightsH
            let active = L.panelRect(height: h).union(L.gearRect(panel: h)).insetBy(dx: -4, dy: -4)
            return MouseResult(interactive: active.contains(p))
        }
    }

    /// Cards without history are shorter.
    func cardHeight(for row: UsageRow) -> CGFloat {
        let ins = insights(for: settings)
        return ins.hasHistory && ins.slots.contains(where: { ($0.byModel[row.id] ?? 0) > 0 }) ? Layout.cardH : Layout.cardHShort
    }
}
