import SwiftUI

/// Text colours for the panel; both clear 4.5:1 on black.
enum InsightsInk {
    static let primary = Color.white
    static let body = Color.white.opacity(0.88)
    static let secondary = Color.white.opacity(0.64)
    static let tertiary = Color.white.opacity(0.55)
}

enum InsightsFormat {
    /// Like `Fmt.money`, but never shows a tiny real amount as zero and shortens millions.
    static func money(_ v: Double, _ symbol: String) -> String {
        guard v.isFinite else { return symbol + "0.00" }
        if v > 0 && v < 0.005 { return "<" + symbol + "0.01" }
        if abs(v) >= 1_000_000 {
            let m = String(format: "%.1f", abs(v) / 1_000_000)
            return (v < 0 ? "−" : "") + symbol + (m.hasSuffix(".0") ? String(m.dropLast(2)) : m) + "M"
        }
        return Fmt.money(v, symbol)
    }

    static func count(_ n: Int) -> String {
        if n < 100_000 {
            let f = NumberFormatter()
            f.numberStyle = .decimal
            return f.string(from: NSNumber(value: n)) ?? "\(n)"
        }
        if n < 1_000_000 { return String(format: "%.0fK", Double(n) / 1_000) }
        return String(format: "%.1fM", Double(n) / 1_000_000)
    }

    static func share(_ f: Double) -> String {
        if f > 0 && f < 0.005 { return "<1%" }
        return Fmt.percent(f)
    }
}

/// Money text whose number can be animated (count-up).
private struct CountingMoney: View, Animatable {
    var value: Double
    let symbol: String
    var animatableData: Double {
        get { value }
        set { value = newValue }
    }
    var body: some View { Text(InsightsFormat.money(value, symbol)) }
}

private struct ScrollMetrics: Equatable {
    var offset: CGFloat = 0
    var height: CGFloat = 0
}

private struct ScrollMetricsKey: PreferenceKey {
    static var defaultValue = ScrollMetrics()
    static func reduce(value: inout ScrollMetrics, nextValue: () -> ScrollMetrics) { value = nextValue() }
}

struct InsightsPanel: View {
    static let size = CGSize(width: 372, height: 632)

    let insights: Insights
    /// Every model with spend in the period, highest first (not capped at the sidebar's six).
    let rows: [UsageRow]
    let symbol: String
    let mode: DataMode
    let scanning: Bool
    /// The clock the chart uses to tell hours that have not happened yet. Tests pass a fixed one.
    var now: Date = Date()
    @Binding var period: Period
    let onClose: () -> Void

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var shownTotal: Double = 0
    @State private var copy: CopyState = .idle
    @State private var copyTask: Task<Void, Never>?
    @State private var closeHover = false
    @State private var metrics = ScrollMetrics()
    @State private var listHeight: CGFloat = 0
    @State private var sharesShown = false

    private enum CopyState { case idle, copied, failed }

    private let pad: CGFloat = 20

    private var isEmpty: Bool { insights.spent <= 0 && insights.requests == 0 && insights.tokens <= 0 }
    private var isLoading: Bool { scanning && mode == .live && isEmpty }
    private var history: Bool { insights.hasHistory && mode != .manual }

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 28, style: .continuous).fill(Color.panel)
            RoundedRectangle(cornerRadius: 28, style: .continuous).strokeBorder(Color.white.opacity(0.06), lineWidth: 1)
            VStack(spacing: 0) {
                header
                    .padding(.horizontal, pad)
                    .padding(.top, 16)
                pills
                    .padding(.horizontal, pad)
                    .padding(.top, 10)
                summary
                    .padding(.horizontal, pad)
                    .padding(.top, 10)
                if isLoading {
                    placeholder(loading: true)
                } else if isEmpty {
                    placeholder(loading: false)
                } else {
                    if history {
                        SpendChart(slots: insights.slots, period: period, now: now, symbol: symbol, models: chartModels)
                            .padding(.horizontal, pad)
                            .padding(.top, 8)
                    } else {
                        manualNote
                            .padding(.horizontal, pad)
                            .padding(.top, 8)
                    }
                    stats
                        .padding(.horizontal, pad)
                        .padding(.top, 8)
                    lists
                        .padding(.top, 8)
                }
                footer
            }
        }
        .frame(width: Self.size.width, height: Self.size.height)
        .foregroundStyle(InsightsInk.primary)
        .environment(\.colorScheme, .dark)
        .onAppear {
            if reduceMotion { shownTotal = insights.spent } else { withAnimation(.easeOut(duration: 0.8)) { shownTotal = insights.spent } }
            sharesShown = true
        }
        .onChange(of: insights.spent) { _, v in
            if reduceMotion { shownTotal = v } else { withAnimation(.easeOut(duration: 0.45)) { shownTotal = v } }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Insights")
    }

    private var chartModels: [String: ChartModel] {
        Dictionary(rows.map { ($0.id, ChartModel(name: $0.name, color: Palette.color($0.colorIndex))) },
                   uniquingKeysWith: { a, _ in a })
    }

    // MARK: header

    private var header: some View {
        HStack(spacing: 10) {
            Text("Insights")
                .font(.system(size: 16, weight: .semibold))
            if mode == .demo {
                Text("Sample data")
                    .font(.system(size: 10, weight: .medium))
                    .foregroundStyle(InsightsInk.secondary)
                    .padding(.horizontal, 7)
                    .padding(.vertical, 2.5)
                    .overlay(Capsule().strokeBorder(Color.white.opacity(0.22), lineWidth: 1))
            }
            Spacer(minLength: 8)
            Button(action: onClose) {
                Image(systemName: "xmark")
                    .font(.system(size: 9, weight: .bold))
                    .foregroundStyle(.white.opacity(closeHover ? 1 : 0.75))
                    .frame(width: 22, height: 22)
                    .background(Circle().fill(Color.white.opacity(closeHover ? 0.18 : 0.1)))
                    .contentShape(Circle())
            }
            .buttonStyle(.plain)
            .keyboardShortcut(.cancelAction)
            .trackHover { closeHover = $0 }
            .accessibilityLabel("Close Insights")
        }
        .frame(height: 24)
    }

    // MARK: period

    private var pills: some View {
        PeriodPills(period: $period)
    }

    // MARK: total, change, forecast

    private var summary: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(alignment: .bottom, spacing: 12) {
                CountingMoney(value: shownTotal, symbol: symbol)
                    .font(.system(size: 38, weight: .semibold).monospacedDigit())
                    .lineLimit(1)
                    .minimumScaleFactor(0.5)
                    .layoutPriority(1)
                    .accessibilityLabel("Total \(InsightsFormat.money(insights.spent, symbol)), \(period.title)")
                Spacer(minLength: 0)
                if let d = delta { deltaView(d) }
            }
            Text(forecastText ?? " ")
                .font(.system(size: 12))
                .foregroundStyle(InsightsInk.secondary)
                .lineLimit(1)
                .minimumScaleFactor(0.85)
                .frame(height: 16, alignment: .leading)
                .opacity(forecastText == nil ? 0 : 1)
        }
    }

    private struct Delta {
        let arrow: String
        let value: String
        let label: String
    }

    private var delta: Delta? {
        guard history, !isEmpty, period != .month, let prev = insights.previous else { return nil }
        let label = period == .today ? "vs yesterday by now" : "vs previous 7 days"
        if prev <= 0 { return Delta(arrow: "▲", value: "New", label: label) }
        let r = insights.spent / prev - 1
        if abs(r) < 0.005 { return Delta(arrow: "", value: "No change", label: label) }
        let pct = abs(r) * 100
        let text = pct >= 1000 ? ">999%" : "\(Int(pct.rounded()))%"
        return Delta(arrow: r > 0 ? "▲" : "▼", value: text, label: label)
    }

    private func deltaView(_ d: Delta) -> some View {
        VStack(alignment: .trailing, spacing: 1) {
            HStack(spacing: 4) {
                if !d.arrow.isEmpty {
                    Text(d.arrow).font(.system(size: 9))
                }
                Text(d.value).font(.system(size: 15, weight: .semibold).monospacedDigit())
            }
            .foregroundStyle(InsightsInk.body)
            Text(d.label)
                .font(.system(size: 11))
                .foregroundStyle(InsightsInk.secondary)
        }
        .lineLimit(1)
        .fixedSize()
        .padding(.bottom, 3)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(d.arrow == "▲" ? "Up" : d.arrow == "▼" ? "Down" : "") \(d.value) \(d.label)")
    }

    private var forecastText: String? {
        guard history, insights.spent > 0, let f = insights.forecast else { return nil }
        switch f.kind {
        case .endOfDay: return "On pace for \(InsightsFormat.money(f.value, symbol)) today"
        case .per30Days: return "≈ \(InsightsFormat.money(f.value, symbol)) / 30 days"
        case .perDay: return "≈ \(InsightsFormat.money(f.value, symbol)) / day"
        }
    }

    // MARK: placeholder states

    private func placeholder(loading: Bool) -> some View {
        VStack(spacing: 8) {
            if loading {
                ProgressView().controlSize(.small)
            } else {
                Image(systemName: "chart.bar").font(.system(size: 20, weight: .light))
            }
            Text(loading ? "Reading your logs" : "No usage in this period")
                .font(.system(size: 13, weight: .medium))
            if !loading {
                Text(period == .today ? "Spend appears here as you work." : "Try a longer period.")
                    .font(.system(size: 11.5))
            }
        }
        .foregroundStyle(InsightsInk.secondary)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .accessibilityElement(children: .combine)
    }

    private var manualNote: some View {
        HStack(alignment: .top, spacing: 8) {
            Image(systemName: "info.circle").font(.system(size: 12))
            Text("Manual mode has totals only, so there is no chart, forecast or project list.")
                .font(.system(size: 12))
                .fixedSize(horizontal: false, vertical: true)
        }
        .foregroundStyle(InsightsInk.secondary)
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(12)
        .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(Color.white.opacity(0.05)))
    }

    // MARK: stats

    private var stats: some View {
        HStack(alignment: .top, spacing: 8) {
            stat("Requests", insights.requests > 0 || history ? InsightsFormat.count(insights.requests) : "—")
            stat("Tokens", Fmt.tokens(insights.tokens))
            stat("Last hour", history ? InsightsFormat.money(insights.lastHour, symbol) : "—")
            stat("Cached", history ? Fmt.percent(insights.cacheHitRate) : "—",
                 note: history && insights.cacheSaved >= 0.005 ? "saved \(InsightsFormat.money(insights.cacheSaved, symbol))" : nil)
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 8)
        .frame(maxWidth: .infinity)
        .frame(height: 64, alignment: .top)
        .background(RoundedRectangle(cornerRadius: 14, style: .continuous).fill(Color.white.opacity(0.05)))
    }

    private func stat(_ label: String, _ value: String, note: String? = nil) -> some View {
        VStack(alignment: .leading, spacing: 1) {
            Text(value)
                .font(.system(size: 15, weight: .semibold).monospacedDigit())
                .lineLimit(1)
                .minimumScaleFactor(0.7)
            Text(label)
                .font(.system(size: 11))
                .foregroundStyle(InsightsInk.secondary)
                .lineLimit(1)
            if let note {
                Text(note)
                    .font(.system(size: 10).monospacedDigit())
                    .foregroundStyle(InsightsInk.tertiary)
                    .lineLimit(1)
                    .minimumScaleFactor(0.8)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(label): \(value)\(note.map { ", " + $0 } ?? "")")
    }

    // MARK: models and projects

    private var lists: some View {
        let total = rows.reduce(0) { $0 + $1.spent }
        let denominator = total > 0 ? total : max(insights.spent, 0)
        let projects = history ? Array(insights.projects.prefix(5)) : []
        return GeometryReader { geo in
            let viewH = geo.size.height
            let overflowBelow = metrics.height - metrics.offset - viewH > 2
            let overflowAbove = metrics.offset > 2
            ScrollView(.vertical, showsIndicators: false) {
                VStack(alignment: .leading, spacing: 0) {
                    sectionTitle("Models")
                    if rows.isEmpty {
                        Text("No models with usage")
                            .font(.system(size: 12)).foregroundStyle(InsightsInk.secondary)
                            .frame(height: 28)
                    }
                    ForEach(rows) { r in
                        modelRow(r, share: denominator > 0 ? r.spent / denominator : 0)
                    }
                    if !projects.isEmpty {
                        sectionTitle("Projects").padding(.top, 14)
                        ForEach(projects) { p in
                            projectRow(p, fraction: insights.spent > 0 ? p.spent / insights.spent : 0)
                        }
                    }
                }
                .padding(.horizontal, pad)
                .padding(.bottom, 8)
                .background(GeometryReader { g in
                    Color.clear.preference(key: ScrollMetricsKey.self,
                                           value: ScrollMetrics(offset: -g.frame(in: .named("insights-scroll")).minY, height: g.size.height))
                })
            }
            .coordinateSpace(name: "insights-scroll")
            .onPreferenceChange(ScrollMetricsKey.self) { metrics = $0 }
            .mask {
                VStack(spacing: 0) {
                    LinearGradient(colors: [overflowAbove ? .clear : .black, .black], startPoint: .top, endPoint: .bottom)
                        .frame(height: 14)
                    Rectangle()
                    LinearGradient(colors: [.black, overflowBelow ? .clear : .black], startPoint: .top, endPoint: .bottom)
                        .frame(height: 18)
                }
            }
        }
        .frame(maxHeight: .infinity)
    }

    private func sectionTitle(_ t: String) -> some View {
        Text(t)
            .font(.system(size: 12, weight: .semibold))
            .foregroundStyle(InsightsInk.secondary)
            .frame(height: 24, alignment: .bottomLeading)
            .accessibilityAddTraits(.isHeader)
    }

    private func modelRow(_ r: UsageRow, share: Double) -> some View {
        let color = Palette.color(r.colorIndex)
        return HStack(spacing: 8) {
            ZStack {
                Circle().fill(color.opacity(0.16))
                Image(systemName: r.icon)
                    .font(.system(size: 10, weight: .semibold))
                    .foregroundStyle(color)
            }
            .frame(width: 22, height: 22)
            Text(r.name)
                .font(.system(size: 12))
                .foregroundStyle(InsightsInk.body)
                .lineLimit(1)
                .truncationMode(.tail)
                .frame(maxWidth: .infinity, alignment: .leading)
                .help(r.name)
            ThinBar(fraction: sharesShown ? share : 0, color: color, animated: !reduceMotion)
                .frame(width: 60)
            Text(InsightsFormat.money(r.spent, symbol))
                .font(.system(size: 12).monospacedDigit())
                .foregroundStyle(InsightsInk.body)
                .lineLimit(1)
                .minimumScaleFactor(0.75)
                .frame(width: 58, alignment: .trailing)
            Text(InsightsFormat.share(share))
                .font(.system(size: 12).monospacedDigit())
                .foregroundStyle(InsightsInk.secondary)
                .lineLimit(1)
                .frame(width: 44, alignment: .trailing)
        }
        .frame(height: 28)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(r.name), \(InsightsFormat.money(r.spent, symbol)), \(InsightsFormat.share(share)) of spend")
    }

    private func projectRow(_ p: ProjectUsage, fraction: Double) -> some View {
        HStack(spacing: 8) {
            Text(p.name)
                .font(.system(size: 12))
                .foregroundStyle(InsightsInk.body)
                .lineLimit(1)
                .truncationMode(.middle)
                .frame(width: 130, alignment: .leading)
                .help(p.name)
            ThinBar(fraction: sharesShown ? fraction : 0, color: ChartInk.bar.opacity(0.7), animated: !reduceMotion)
            Text(InsightsFormat.money(p.spent, symbol))
                .font(.system(size: 12).monospacedDigit())
                .foregroundStyle(InsightsInk.body)
                .lineLimit(1)
                .minimumScaleFactor(0.75)
                .frame(width: 58, alignment: .trailing)
            Text("\(InsightsFormat.count(p.requests)) req")
                .font(.system(size: 11).monospacedDigit())
                .foregroundStyle(InsightsInk.secondary)
                .lineLimit(1)
                .minimumScaleFactor(0.8)
                .frame(width: 44, alignment: .trailing)
        }
        .frame(height: 28)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(p.name), \(InsightsFormat.money(p.spent, symbol)), \(p.requests) requests")
    }

    // MARK: footer

    private var footer: some View {
        VStack(spacing: 0) {
            Rectangle().fill(Color.white.opacity(0.08)).frame(height: 1)
            HStack(spacing: 8) {
                Text("Estimated at API list prices")
                    .font(.system(size: 11))
                    .foregroundStyle(InsightsInk.tertiary)
                    .lineLimit(1)
                Spacer(minLength: 8)
                CopyButton(state: copy == .copied ? .copied : copy == .failed ? .failed : .idle,
                           enabled: !isEmpty && !isLoading, action: copyImage)
            }
            .padding(.horizontal, pad)
            .frame(height: 46)
        }
    }

    private func copyImage() {
        let ok = ShareCard.copy(insights: insights, rows: rows, symbol: symbol)
        copy = ok ? .copied : .failed
        copyTask?.cancel()
        copyTask = Task { @MainActor in
            try? await Task.sleep(nanoseconds: 1_500_000_000)
            if !Task.isCancelled { copy = .idle }
        }
    }
}

// MARK: - Small controls

private struct PeriodPills: View {
    @Binding var period: Period
    @Namespace private var ns
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private static let titles: [Period: String] = [.today: "Today", .week: "7 days", .month: "30 days"]

    var body: some View {
        HStack(spacing: 2) {
            ForEach(Period.allCases, id: \.self) { p in
                let selected = period == p
                Button {
                    if reduceMotion { period = p } else { withAnimation(.spring(response: 0.3, dampingFraction: 0.85)) { period = p } }
                } label: {
                    Text(Self.titles[p] ?? p.title)
                        .font(.system(size: 12, weight: selected ? .semibold : .regular))
                        .foregroundStyle(selected ? Color.white : Color.white.opacity(0.62))
                        .lineLimit(1)
                        .frame(maxWidth: .infinity)
                        .frame(height: 24)
                        .background {
                            if selected {
                                RoundedRectangle(cornerRadius: 9, style: .continuous)
                                    .fill(Color.white.opacity(0.14))
                                    .matchedGeometryEffect(id: "pill", in: ns)
                            }
                        }
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel(p.title)
                .accessibilityAddTraits(selected ? [.isButton, .isSelected] : .isButton)
            }
        }
        .padding(2)
        .background(RoundedRectangle(cornerRadius: 11, style: .continuous).fill(Color.faint))
    }
}

/// A 3 pt share bar that grows in once and follows changes.
private struct ThinBar: View {
    let fraction: Double
    let color: Color
    let animated: Bool

    var body: some View {
        GeometryReader { geo in
            ZStack(alignment: .leading) {
                Capsule().fill(Color.white.opacity(0.08))
                Capsule().fill(color)
                    .frame(width: fraction > 0 ? max(3, geo.size.width * CGFloat(min(fraction, 1))) : 0)
            }
            .animation(animated ? .smooth(duration: 0.5) : nil, value: fraction)
        }
        .frame(height: 3)
        .frame(maxWidth: .infinity)
    }
}

private struct CopyButton: View {
    enum State { case idle, copied, failed }
    let state: State
    let enabled: Bool
    let action: () -> Void
    @SwiftUI.State private var hover = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 5) {
                Image(systemName: state == .copied ? "checkmark" : "square.on.square")
                    .font(.system(size: 10, weight: .semibold))
                Text(label)
                    .font(.system(size: 12, weight: .medium))
                    .contentTransition(.opacity)
            }
            .foregroundStyle(.white.opacity(enabled ? 1 : 0.4))
            .padding(.horizontal, 12)
            .frame(height: 28)
            .background(Capsule().fill(Color.white.opacity(hover && enabled ? 0.2 : 0.12)))
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .disabled(!enabled)
        .trackHover { hover = $0 }
        .animation(.easeInOut(duration: 0.15), value: state)
        .accessibilityLabel(label)
    }

    private var label: String {
        switch state {
        case .idle: return "Copy image"
        case .copied: return "Copied"
        case .failed: return "Could not copy"
        }
    }
}
