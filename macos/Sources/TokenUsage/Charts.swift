import AppKit
import SwiftUI

// MARK: - Shared pieces

enum ChartInk {
    /// The one bar hue: a barely cool white, so it never competes with the model colours.
    static let bar = Color(red: 0.80, green: 0.86, blue: 0.98)
    static let grid = Color.white.opacity(0.08)
    static let axis = Color.white.opacity(0.18)
    /// 5.3:1 on black.
    static let label = Color.white.opacity(0.55)
}

enum ChartMath {
    private static let steps: [Double] = [1, 1.2, 1.6, 2, 2.4, 3, 4, 5, 6, 8, 10]

    /// Smallest round number at least `v` whose half is round too; steps are close, so bars fill the chart.
    static func niceMax(_ v: Double) -> Double {
        guard v > 0, v.isFinite else { return 1 }
        let e = pow(10, floor(log10(v)))
        let m = v / e
        return (Self.steps.first { m <= $0 + 0.0001 } ?? 10) * e
    }

    /// Axis tick money: short, no trailing zeros.
    static func axisMoney(_ v: Double, _ symbol: String) -> String {
        if v >= 1_000_000 { return symbol + trim(String(format: "%.1f", v / 1_000_000)) + "M" }
        if v >= 10_000 { return symbol + String(format: "%.0f", v / 1_000) + "K" }
        if v >= 1_000 { return symbol + trim(String(format: "%.1f", v / 1_000)) + "K" }
        if v >= 10 { return symbol + String(format: "%.0f", v) }
        if v >= 1 { return symbol + trim(String(format: "%.2f", v)) }
        if v >= 0.1 { return symbol + trim(String(format: "%.2f", v)) }
        if v >= 0.01 { return symbol + trim(String(format: "%.3f", v)) }
        return symbol + trim(String(format: "%.4f", v))
    }

    private static func trim(_ s: String) -> String {
        guard s.contains(".") else { return s }
        var t = s
        while t.hasSuffix("0") { t.removeLast() }
        if t.hasSuffix(".") { t.removeLast() }
        return t
    }

    struct Tick { let index: Int; let text: String }

    /// Few, quiet labels: 12 AM / 6 AM / 12 PM / 6 PM, every weekday, or one date a week.
    static func xTicks(_ slots: [Slot], _ period: Period, calendar: Calendar = .current) -> [Tick] {
        let n = slots.count
        guard n > 0 else { return [] }
        switch period {
        case .today:
            var seen = Set<Int>()
            var out: [Tick] = []
            for (i, s) in slots.enumerated() {
                let h = calendar.component(.hour, from: s.start)
                if h % 6 == 0, seen.insert(h).inserted { out.append(Tick(index: i, text: ChartText.hour.string(from: s.start))) }
            }
            return out
        case .week:
            return slots.enumerated().map { Tick(index: $0.offset, text: ChartText.weekday.string(from: $0.element.start)) }
        case .month:
            return slots.indices.filter { (n - 1 - $0) % 7 == 0 }
                .map { Tick(index: $0, text: ChartText.monthDay.string(from: slots[$0].start)) }
        }
    }

    static func title(_ s: Slot, _ period: Period) -> String {
        switch period {
        case .today: return "\(ChartText.hour.string(from: s.start)) – \(ChartText.hour.string(from: s.end))"
        case .week, .month: return ChartText.dayFull.string(from: s.start)
        }
    }
}

enum ChartText {
    private static func make(_ template: String) -> DateFormatter {
        let f = DateFormatter()
        f.setLocalizedDateFormatFromTemplate(template)
        return f
    }
    static let hour = make("j")
    static let weekday = make("EEE")
    static let monthDay = make("MMM d")
    static let dayFull = make("EEE MMM d")
}

/// Identity of a model in the tooltip: a colour dot and a name.
struct ChartModel: Equatable {
    let name: String
    let color: Color
}

// MARK: - Pointer tracking without key status

/// Tracks the pointer with an always-active tracking area, so hover works in a non-key, non-activating panel.
/// The view is invisible to clicks.
struct HoverArea: NSViewRepresentable {
    var onMove: (CGPoint?) -> Void

    func makeNSView(context: Context) -> TrackingView {
        let v = TrackingView()
        v.onMove = onMove
        return v
    }

    func updateNSView(_ v: TrackingView, context: Context) { v.onMove = onMove }

    final class TrackingView: NSView {
        var onMove: (CGPoint?) -> Void = { _ in }
        private var area: NSTrackingArea?

        override var isFlipped: Bool { true }
        override func hitTest(_ point: NSPoint) -> NSView? { nil }

        override func updateTrackingAreas() {
            super.updateTrackingAreas()
            if let a = area { removeTrackingArea(a) }
            let a = NSTrackingArea(rect: .zero, options: [.mouseMoved, .mouseEnteredAndExited, .activeAlways, .inVisibleRect],
                                   owner: self, userInfo: nil)
            addTrackingArea(a)
            area = a
        }

        override func mouseEntered(with event: NSEvent) { onMove(convert(event.locationInWindow, from: nil)) }
        override func mouseMoved(with event: NSEvent) { onMove(convert(event.locationInWindow, from: nil)) }
        override func mouseExited(with event: NSEvent) { onMove(nil) }
    }
}

extension View {
    func trackPointer(_ f: @escaping (CGPoint?) -> Void) -> some View { background(HoverArea(onMove: f)) }
    func trackHover(_ f: @escaping (Bool) -> Void) -> some View { background(HoverArea { f($0 != nil) }) }
}

/// A bar with a rounded data end and a square baseline.
struct BarShape: View {
    let width: CGFloat
    let height: CGFloat
    var radius: CGFloat = 4
    let fill: Color

    var body: some View {
        let r = max(0, min(radius, width / 2, height / 2))
        UnevenRoundedRectangle(topLeadingRadius: r, bottomLeadingRadius: 0, bottomTrailingRadius: 0, topTrailingRadius: r,
                               style: .continuous)
            .fill(fill)
            .frame(width: width, height: height)
    }
}

// MARK: - Spend chart

struct SpendChart: View {
    static let plotHeight: CGFloat = 96
    static let axisHeight: CGFloat = 18
    static let gutter: CGFloat = 38

    let slots: [Slot]
    let period: Period
    let now: Date
    let symbol: String
    let models: [String: ChartModel]

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var appeared = false
    @State private var pointer: Int?
    @State private var keyIndex: Int?
    @FocusState private var focused: Bool

    private var shown: Int? { pointer ?? (focused ? keyIndex : nil) }

    var body: some View {
        GeometryReader { geo in
            let n = max(slots.count, 1)
            let plotW = max(geo.size.width - Self.gutter, 1)
            let slotW = plotW / CGFloat(n)
            let barW = max(1, min(24, slotW - 2))
            let peak = slots.map(\.spent).max() ?? 0
            let yMax = ChartMath.niceMax(peak)
            let plotH = Self.plotHeight

            ZStack(alignment: .topLeading) {
                grid(plotW: plotW, plotH: plotH, yMax: yMax, width: geo.size.width)
                bars(slotW: slotW, barW: barW, plotH: plotH, yMax: yMax)
                    .frame(width: plotW, height: plotH, alignment: .topLeading)
                axisLabels(slotW: slotW, plotW: plotW, plotH: plotH)
                if let i = shown, slots.indices.contains(i) {
                    tooltip(index: i, slotW: slotW, plotW: plotW, width: geo.size.width)
                        .transition(.opacity)
                }
            }
            .frame(width: geo.size.width, height: Self.plotHeight + Self.axisHeight, alignment: .topLeading)
            .contentShape(Rectangle())
            .trackPointer { p in
                guard let p, p.x >= 0, p.x < plotW, p.y >= -4, p.y <= plotH + Self.axisHeight + 4 else {
                    if pointer != nil { pointer = nil }
                    return
                }
                let i = min(max(Int(p.x / slotW), 0), slots.count - 1)
                if pointer != i { pointer = i }
            }
        }
        .frame(height: Self.plotHeight + Self.axisHeight)
        .id(slots.count)
        .onAppear { appeared = true }
        .focusable()
        .focusEffectDisabled()
        .focused($focused)
        .onKeyPress(.leftArrow) { step(-1) }
        .onKeyPress(.rightArrow) { step(1) }
        .onChange(of: focused) { _, f in
            if !f { keyIndex = nil }
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(summary)
        .accessibilityChartDescriptor(SpendChartDescriptor(slots: slots, period: period, symbol: symbol, summary: summary))
    }

    private var lastPast: Int { slots.lastIndex { $0.start <= now } ?? max(slots.count - 1, 0) }

    private func step(_ d: Int) -> KeyPress.Result {
        guard !slots.isEmpty else { return .ignored }
        keyIndex = min(max((keyIndex ?? lastPast) + d, 0), slots.count - 1)
        return .handled
    }

    // MARK: pieces

    private func grid(plotW: CGFloat, plotH: CGFloat, yMax: Double, width: CGFloat) -> some View {
        ZStack(alignment: .topLeading) {
            ForEach([0.0, 0.5], id: \.self) { f in
                let y = plotH * CGFloat(f)
                Rectangle().fill(ChartInk.grid).frame(width: plotW, height: 1).offset(y: y)
                Text(ChartMath.axisMoney(yMax * (1 - f), symbol))
                    .font(.system(size: 10).monospacedDigit())
                    .foregroundStyle(ChartInk.label)
                    .lineLimit(1)
                    .minimumScaleFactor(0.7)
                    .frame(width: Self.gutter - 6, alignment: .trailing)
                    .offset(x: plotW + 6, y: y - 6)
            }
            Rectangle().fill(ChartInk.axis).frame(width: plotW, height: 1).offset(y: plotH)
        }
        .animation(reduceMotion ? nil : .easeOut(duration: 0.3), value: yMax)
    }

    private func bars(slotW: CGFloat, barW: CGFloat, plotH: CGFloat, yMax: Double) -> some View {
        HStack(spacing: 0) {
            ForEach(Array(slots.enumerated()), id: \.offset) { i, s in
                let future = s.start > now
                let target: CGFloat = s.spent > 0 ? min(plotH, max(1, CGFloat(s.spent / yMax) * plotH)) : 0
                let isShown = shown == i
                ZStack(alignment: .bottom) {
                    if isShown {
                        RoundedRectangle(cornerRadius: 4, style: .continuous)
                            .fill(Color.white.opacity(0.06))
                            .frame(width: slotW, height: plotH)
                    }
                    if future {
                        // Hours that have not happened yet: a faint tick, never a bar.
                        Capsule().fill(Color.white.opacity(0.22)).frame(width: 2, height: 4)
                            .offset(y: -1)
                    } else {
                        BarShape(width: barW, height: appeared ? target : 0,
                                 fill: ChartInk.bar.opacity(shown == nil || isShown ? (isShown ? 1 : 0.85) : 0.4))
                            .animation(reduceMotion ? nil : .easeOut(duration: 0.55).delay(Double(i) * 0.014), value: appeared)
                            .animation(reduceMotion ? nil : .smooth(duration: 0.4), value: target)
                    }
                }
                .frame(width: slotW, height: plotH, alignment: .bottom)
                .animation(reduceMotion ? nil : .easeOut(duration: 0.12), value: shown)
            }
        }
    }

    private func axisLabels(slotW: CGFloat, plotW: CGFloat, plotH: CGFloat) -> some View {
        ZStack(alignment: .topLeading) {
            ForEach(ChartMath.xTicks(slots, period), id: \.index) { t in
                let cx = (CGFloat(t.index) + 0.5) * slotW
                Text(t.text)
                    .font(.system(size: 10))
                    .foregroundStyle(ChartInk.label)
                    .lineLimit(1)
                    .fixedSize()
                    .position(x: min(max(cx, 16), plotW + Self.gutter - 16), y: plotH + 10)
            }
        }
        .frame(width: plotW + Self.gutter, height: plotH + Self.axisHeight, alignment: .topLeading)
        .allowsHitTesting(false)
    }

    private func tooltip(index i: Int, slotW: CGFloat, plotW: CGFloat, width: CGFloat) -> some View {
        let s = slots[i]
        let w = ChartTooltip.width
        let cx = (CGFloat(i) + 0.5) * slotW
        // Right of the column when it fits inside the chart, otherwise left; never past either edge.
        var x = cx + slotW / 2 + 8
        if x + w > width { x = cx - slotW / 2 - 8 - w }
        x = min(max(x, 0), width - w)
        return ChartTooltip(slot: s, period: period, future: s.start > now, symbol: symbol, models: models)
            .frame(width: w)
            .offset(x: x, y: -2)
            .allowsHitTesting(false)
    }

    private var summary: String {
        let total = slots.reduce(0) { $0 + $1.spent }
        let peak = slots.max { $0.spent < $1.spent }
        var s = "Spend by \(period == .today ? "hour" : "day"), total \(InsightsFormat.money(total, symbol))."
        if let peak, peak.spent > 0 {
            s += " Highest: \(ChartMath.title(peak, period)), \(InsightsFormat.money(peak.spent, symbol))."
        }
        return s
    }
}

private struct SpendChartDescriptor: AXChartDescriptorRepresentable {
    let slots: [Slot]
    let period: Period
    let symbol: String
    let summary: String

    func makeChartDescriptor() -> AXChartDescriptor { build() }
    func updateChartDescriptor(_ descriptor: AXChartDescriptor) {
        let d = build()
        descriptor.title = d.title
        descriptor.summary = d.summary
        descriptor.xAxis = d.xAxis
        descriptor.yAxis = d.yAxis
        descriptor.series = d.series
    }

    private func build() -> AXChartDescriptor {
        var seen: [String: Int] = [:]
        let labels = slots.map { s -> String in
            let t = ChartMath.title(s, period)
            seen[t, default: 0] += 1
            return seen[t]! > 1 ? "\(t) (again)" : t
        }
        let peak = max(slots.map(\.spent).max() ?? 0, 0.01)
        let x = AXCategoricalDataAxisDescriptor(title: period == .today ? "Hour" : "Day", categoryOrder: labels)
        let y = AXNumericDataAxisDescriptor(title: "Spend", range: 0...peak, gridlinePositions: []) {
            InsightsFormat.money($0, symbol)
        }
        let points = zip(labels, slots).map { AXDataPoint(x: $0, y: $1.spent) }
        let series = AXDataSeriesDescriptor(name: "Spend", isContinuous: false, dataPoints: points)
        return AXChartDescriptor(title: "Spend", summary: summary, xAxis: x, yAxis: y, additionalAxes: [], series: [series])
    }
}

struct ChartTooltip: View {
    static let width: CGFloat = 168

    let slot: Slot
    let period: Period
    let future: Bool
    let symbol: String
    let models: [String: ChartModel]

    var body: some View {
        let top = slot.byModel.filter { $0.value > 0 }.sorted { $0.value > $1.value }
        VStack(alignment: .leading, spacing: 4) {
            Text(ChartMath.title(slot, period))
                .font(.system(size: 11))
                .foregroundStyle(Color.white.opacity(0.65))
                .lineLimit(1)
            if future {
                Text("Not yet")
                    .font(.system(size: 13, weight: .medium))
                    .foregroundStyle(Color.white.opacity(0.85))
            } else {
                Text(slot.spent > 0 ? InsightsFormat.money(slot.spent, symbol) : "No spend")
                    .font(.system(size: 15, weight: .semibold).monospacedDigit())
                    .foregroundStyle(.white)
                    .lineLimit(1)
                    .minimumScaleFactor(0.7)
                if !top.isEmpty {
                    VStack(spacing: 3) {
                        ForEach(Array(top.prefix(4)), id: \.key) { id, v in
                            let m = models[id]
                            HStack(spacing: 6) {
                                Circle().fill(m?.color ?? Color.white.opacity(0.4)).frame(width: 6, height: 6)
                                Text(m?.name ?? id)
                                    .font(.system(size: 11))
                                    .foregroundStyle(Color.white.opacity(0.8))
                                    .lineLimit(1)
                                    .truncationMode(.tail)
                                Spacer(minLength: 4)
                                Text(InsightsFormat.money(v, symbol))
                                    .font(.system(size: 11).monospacedDigit())
                                    .foregroundStyle(Color.white.opacity(0.8))
                                    .lineLimit(1)
                            }
                        }
                        if top.count > 4 {
                            Text("+\(top.count - 4) more")
                                .font(.system(size: 10))
                                .foregroundStyle(ChartInk.label)
                                .frame(maxWidth: .infinity, alignment: .leading)
                        }
                    }
                    .padding(.top, 3)
                }
            }
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 8)
        .background {
            RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Color(white: 0.12))
            RoundedRectangle(cornerRadius: 10, style: .continuous).strokeBorder(Color.white.opacity(0.12), lineWidth: 1)
        }
        .shadow(color: .black.opacity(0.5), radius: 8, y: 3)
    }
}

// MARK: - Spark bars (hover card)

/// Minimal bar history without axes, used on the hover card.
struct SparkBars: View {
    let values: [Double]
    let color: Color

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var appeared = false

    var body: some View {
        GeometryReader { geo in
            let n = max(values.count, 1)
            let gap: CGFloat = n > 40 ? 1 : 2
            let barW = max(1, min(8, (geo.size.width - gap * CGFloat(n - 1)) / CGFloat(n)))
            let peak = max(values.max() ?? 0, 0)
            HStack(alignment: .bottom, spacing: gap) {
                ForEach(Array(values.enumerated()), id: \.offset) { i, v in
                    let h: CGFloat = v > 0 && peak > 0 ? max(1, CGFloat(v / peak) * geo.size.height) : 0
                    BarShape(width: barW, height: appeared ? h : 0, radius: 2, fill: color.opacity(v > 0 ? 0.9 : 0))
                        .animation(reduceMotion ? nil : .easeOut(duration: 0.35).delay(Double(i) * 0.008), value: appeared)
                        .animation(reduceMotion ? nil : .smooth(duration: 0.3), value: h)
                        .frame(maxWidth: .infinity, alignment: .center)
                }
            }
            .frame(width: geo.size.width, height: geo.size.height, alignment: .bottom)
            .overlay(alignment: .bottom) {
                Rectangle().fill(Color.white.opacity(0.14)).frame(height: 1)
            }
        }
        .frame(height: 28)
        .onAppear { appeared = true }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("Spend history, \(values.count) bars")
    }
}
