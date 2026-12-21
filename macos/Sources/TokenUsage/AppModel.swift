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
    static let rowH: CGFloat = 74
    static let rowGap: CGFloat = 6
    static let padV: CGFloat = 16
    static let gearD: CGFloat = 42
    static let cardW: CGFloat = 238
    static let cardH: CGFloat = 86
    static let cardOverlap: CGFloat = 22
    static let settingsW: CGFloat = 372
    static let settingsH: CGFloat = 480
    static let maxRows = 6

    let n: Int

    var sidebarH: CGFloat {
        n == 0 ? 96 : Layout.padV * 2 + CGFloat(n) * Layout.rowH + CGFloat(n - 1) * Layout.rowGap
    }
    var sidebarRect: CGRect {
        CGRect(x: Layout.W - Layout.sidebarW, y: Layout.tabCY - sidebarH / 2, width: Layout.sidebarW, height: sidebarH)
    }
    var tabRect: CGRect {
        CGRect(x: Layout.W - Layout.tabW, y: Layout.tabCY - Layout.tabH / 2, width: Layout.tabW, height: Layout.tabH)
    }
    func rowRect(_ i: Int) -> CGRect {
        CGRect(x: Layout.W - Layout.sidebarW,
               y: sidebarRect.minY + Layout.padV + CGFloat(i) * (Layout.rowH + Layout.rowGap),
               width: Layout.sidebarW, height: Layout.rowH)
    }
    func cardRect(_ i: Int) -> CGRect {
        let r = rowRect(i)
        return CGRect(x: sidebarRect.minX - Layout.cardW + Layout.cardOverlap, y: r.midY - Layout.cardH / 2,
                      width: Layout.cardW, height: Layout.cardH)
    }
    func gearCenter(settings: Bool) -> CGPoint {
        var y = sidebarRect.maxY + 16 + Layout.gearD / 2
        if settings { y = max(y, 10 + Layout.settingsH + 14 + Layout.gearD / 2 - 12) }
        return CGPoint(x: Layout.W - Layout.sidebarW / 2, y: y)
    }
    func gearRect(settings: Bool) -> CGRect {
        let c = gearCenter(settings: settings)
        return CGRect(x: c.x - Layout.gearD / 2, y: c.y - Layout.gearD / 2, width: Layout.gearD, height: Layout.gearD)
    }
    var settingsRect: CGRect {
        let g = gearCenter(settings: true)
        let right = g.x - 12
        let bottom = g.y - 12
        return CGRect(x: right - Layout.settingsW, y: bottom - Layout.settingsH, width: Layout.settingsW, height: Layout.settingsH)
    }
}

@MainActor
final class AppModel: ObservableObject {
    enum Phase { case collapsed, sidebar, settings }
    enum SettingsTab { case sidebar, costs }

    @Published var phase: Phase = .collapsed
    @Published var settingsTab: SettingsTab = .sidebar
    @Published var hovered: String?
    @Published var pinned: String?
    @Published private(set) var settings: Settings
    @Published var draft: Settings
    @Published private(set) var rows: [UsageRow] = []
    /// Not published: views read derived rows, and `lastScan` changes alongside it.
    private(set) var records: [UsageRecord] = [] {
        didSet { dataVersion &+= 1; rowsMemo.removeAll(); editableMemo = nil }
    }
    private var dataVersion = 0
    private var rowsMemo: [(MemoKey, [UsageRow])] = []
    private var editableMemo: (MemoKey, [String])?
    @Published private(set) var scanning = false
    @Published private(set) var lastScan: Date?
    @Published private(set) var lastScanFiles = 0
    @Published var showUsageDetails = false
    @Published var showEditRates = false

    private let scanner = LogScanner()
    private var refreshTimer: Timer?
    private var hoverStart: CFTimeInterval?
    private var lastInside: CFTimeInterval = 0

    /// Open, close and layout changes.
    static let spring = Animation.spring(response: 0.36, dampingFraction: 0.86)
    /// Hover feedback: quick, no overshoot, and retargets cleanly when the pointer moves on mid-animation.
    static let hoverSpring = Animation.interactiveSpring(response: 0.26, dampingFraction: 0.9, blendDuration: 0.12)

    private struct MemoKey: Equatable {
        let version: Int
        let settings: Settings
        let day: Date
    }

    private func memoKey(_ s: Settings) -> MemoKey {
        MemoKey(version: dataVersion, settings: s, day: Calendar.current.startOfDay(for: Date()))
    }

    init() {
        let s = Settings.load()
        settings = s
        draft = s
        recompute()
    }

    var layout: Layout { Layout(n: min(rows.count, Layout.maxRows)) }

    var shownModel: String? { hovered ?? pinned }

    var shownIndex: Int? {
        guard let id = shownModel else { return nil }
        return rows.firstIndex { $0.id == id }
    }

    // MARK: data

    func start() {
        refresh()
        let t = Timer(timeInterval: 60, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.refresh() }
        }
        t.tolerance = 15  // let the system batch this wakeup with others
        RunLoop.main.add(t, forMode: .common)
        refreshTimer = t
    }

    func refresh() {
        recompute()  // rolls the period over at midnight
        guard settings.mode == .live || draft.mode == .live, !scanning else { return }
        scanning = true
        scanner.scan { [weak self] result in
            Task { @MainActor in
                guard let self else { return }
                self.scanning = false
                self.lastScan = Date()
                if self.lastScanFiles != result.files { self.lastScanFiles = result.files }
                guard result.changed || self.records.isEmpty else {
                    self.recompute()
                    return
                }
                self.records = result.records
                self.ensurePricing(for: Set(result.records.map(\.model)))
                withAnimation(AppModel.spring) { self.recompute() }
            }
        }
    }

    private func ensurePricing(for ids: Set<String>) {
        func add(to s: inout Settings) {
            for id in ids.sorted() where !s.models.contains(where: { $0.id == id }) {
                s.models.append(Catalog.unknown(id, colorIndex: s.models.count))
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
        let new = rows(for: settings)
        if new != rows { rows = new }
        if let p = pinned, !rows.contains(where: { $0.id == p }) { pinned = nil }
    }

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

    /// Memoized: the settings views call this on every render.
    func rows(for s: Settings) -> [UsageRow] {
        let key = memoKey(s)
        if let hit = rowsMemo.first(where: { $0.0 == key }) { return hit.1 }
        let out = computeRows(s)
        if rowsMemo.count >= 4 { rowsMemo.removeFirst() }
        rowsMemo.append((key, out))
        return out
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
                let usage = ModelUsage(standard: tokens)
                return row(m, usage, s, days: days)
            }
            return Array(list.sorted { $0.spent > $1.spent }.prefix(Layout.maxRows))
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
            return Array(list.sorted { $0.spent > $1.spent }.prefix(Layout.maxRows))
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

    func openSettings() {
        draft = settings
        settingsTab = .sidebar
        hovered = nil
        withAnimation(AppModel.spring) { phase = .settings }
        if draft.mode == .live, records.isEmpty { refresh() }
    }

    func closeSettings() {
        draft = settings
        NSApp.keyWindow?.makeFirstResponder(nil)
        withAnimation(AppModel.spring) {
            phase = .collapsed
            pinned = nil
        }
    }

    func saveChanges() {
        let modeChanged = draft.mode != settings.mode
        settings = draft
        settings.save()
        withAnimation(AppModel.spring) { recompute() }
        if modeChanged && settings.mode == .live { refresh() }
    }

    func togglePin(_ id: String) {
        withAnimation(AppModel.hoverSpring) { pinned = (pinned == id) ? nil : id }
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
            return MouseResult(interactive: false)

        case .sidebar:
            var active = L.sidebarRect.insetBy(dx: -8, dy: -14).union(L.gearRect(settings: false).insetBy(dx: -8, dy: -8))
            var hit: String? = hovered
            var inCard = false
            if let i = shownIndex {
                let c = L.cardRect(i)
                active = active.union(c.insetBy(dx: -6, dy: -6))
                inCard = c.contains(p) && p.x < L.sidebarRect.minX
            }
            // Mouse x is clamped to the screen edge, so treat the far right column as part of the sidebar.
            let inside = active.contains(p) || (p.x >= Layout.W - 2 && p.y > L.sidebarRect.minY && p.y < L.gearRect(settings: false).maxY)
            if inside {
                lastInside = now
                if !inCard {
                    if let i = (0..<min(rows.count, Layout.maxRows)).first(where: {
                        L.rowRect($0).insetBy(dx: 0, dy: -Layout.rowGap / 2).contains(p)
                    }) {
                        hit = rows[i].id
                    } else if L.gearRect(settings: false).insetBy(dx: -8, dy: -8).contains(p) || p.y < L.sidebarRect.minY + 4 {
                        hit = nil
                    }
                }
            } else {
                hit = nil
            }
            if hit != hovered {
                withAnimation(AppModel.hoverSpring) { hovered = hit }
            }
            if !inside && pinned == nil && now - lastInside < 0.35 {
                return MouseResult(interactive: false, recheck: 0.35 - (now - lastInside) + 0.001)
            }
            if !inside && pinned == nil {
                withAnimation(AppModel.spring) {
                    hovered = nil
                    phase = .collapsed
                }
            }
            return MouseResult(interactive: inside)

        case .settings:
            let active = L.settingsRect.union(L.gearRect(settings: true)).insetBy(dx: -4, dy: -4)
            return MouseResult(interactive: active.contains(p))
        }
    }
}
