import AppKit
import SwiftUI

/// The picture behind "Copy image". Never shows project names or paths.
enum ShareCard {
    static let pixelSize = CGSize(width: 1200, height: 675)

    /// Renders the card and puts it on the pasteboard. Returns false if rendering failed.
    @MainActor static func copy(insights: Insights, rows: [UsageRow], symbol: String) -> Bool {
        guard let png = renderPNG(insights: insights, rows: rows, symbol: symbol) else { return false }
        return write(png, to: .general)
    }

    /// 1200x675 px PNG of the card, or nil if rendering failed.
    @MainActor static func renderPNG(insights: Insights, rows: [UsageRow], symbol: String,
                                     now: Date = Date()) -> Data? {
        let renderer = ImageRenderer(content: ShareCardView(insights: insights, rows: rows, symbol: symbol, now: now))
        renderer.proposedSize = ProposedViewSize(pixelSize)
        renderer.scale = 1
        guard let cg = renderer.cgImage else { return nil }
        return NSBitmapImageRep(cgImage: cg).representation(using: .png, properties: [:])
    }

    /// Replaces the contents of `pasteboard` with the image (PNG, plus TIFF for apps that only read that).
    @MainActor static func write(_ png: Data, to pasteboard: NSPasteboard) -> Bool {
        pasteboard.clearContents()
        var ok = pasteboard.setData(png, forType: .png)
        if let tiff = NSImage(data: png)?.tiffRepresentation { ok = pasteboard.setData(tiff, forType: .tiff) && ok }
        return ok
    }
}

private enum CardInk {
    static let secondary = Color.white.opacity(0.66)
    static let tertiary = Color.white.opacity(0.55)
}

struct ShareCardView: View {
    let insights: Insights
    let rows: [UsageRow]
    let symbol: String
    var now: Date = Date()

    private var showsChart: Bool { insights.hasHistory && insights.slots.contains { $0.spent > 0 } }
    private var top: [UsageRow] { Array(rows.filter { $0.spent > 0 }.prefix(5)) }

    var body: some View {
        ZStack(alignment: .topLeading) {
            LinearGradient(colors: [Color(white: 0.075), Color(white: 0.02)], startPoint: .topLeading, endPoint: .bottomTrailing)
            VStack(alignment: .leading, spacing: 0) {
                topBar
                HStack(alignment: .top, spacing: 64) {
                    hero
                    models
                }
                .padding(.top, 34)
                if showsChart {
                    chart.padding(.top, 30)
                }
                Spacer(minLength: 0)
                Text("Estimated at API list prices")
                    .font(.system(size: 18))
                    .foregroundStyle(CardInk.tertiary)
            }
            .padding(.horizontal, 64)
            .padding(.top, 52)
            .padding(.bottom, 40)
        }
        .frame(width: 1200, height: 675)
        .foregroundStyle(.white)
        .environment(\.colorScheme, .dark)
    }

    private var topBar: some View {
        HStack(alignment: .firstTextBaseline) {
            Text("Token Usage")
                .font(.system(size: 30, weight: .semibold))
            Spacer()
            Text("\(insights.period.title)  ·  \(rangeText)")
                .font(.system(size: 24))
                .foregroundStyle(CardInk.secondary)
        }
    }

    private var hero: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(InsightsFormat.money(insights.spent, symbol))
                .font(.system(size: 132, weight: .semibold).monospacedDigit())
                .lineLimit(1)
                .minimumScaleFactor(0.4)
                .frame(maxWidth: 600, alignment: .leading)
            Text("\(Fmt.tokens(insights.tokens)) tokens  ·  \(InsightsFormat.count(insights.requests)) requests")
                .font(.system(size: 30).monospacedDigit())
                .foregroundStyle(CardInk.secondary)
                .lineLimit(1)
                .minimumScaleFactor(0.6)
        }
        .frame(width: 600, alignment: .leading)
    }

    private var models: some View {
        let total = rows.reduce(0) { $0 + $1.spent }
        let denominator = total > 0 ? total : max(insights.spent, 0.000001)
        return VStack(alignment: .leading, spacing: 14) {
            ForEach(top) { r in
                let color = Palette.color(r.colorIndex)
                let share = r.spent / denominator
                VStack(spacing: 6) {
                    HStack(spacing: 10) {
                        Circle().fill(color).frame(width: 12, height: 12)
                        Text(r.name)
                            .font(.system(size: 22))
                            .lineLimit(1)
                            .truncationMode(.tail)
                        Spacer(minLength: 6)
                        Text(InsightsFormat.share(share))
                            .font(.system(size: 22, weight: .medium).monospacedDigit())
                    }
                    GeometryReader { g in
                        ZStack(alignment: .leading) {
                            Capsule().fill(Color.white.opacity(0.1))
                            Capsule().fill(color).frame(width: max(4, g.size.width * CGFloat(min(share, 1))))
                        }
                    }
                    .frame(height: 5)
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .topLeading)
        .padding(.top, 8)
    }

    private var chart: some View {
        CardChart(slots: insights.slots, period: insights.period, now: now, symbol: symbol)
            .frame(height: 190)
    }

    private var rangeText: String {
        let cal = Calendar.current
        let first = insights.slots.first?.start ?? insights.period.start(now: now)
        let last = insights.slots.last.map { $0.end.addingTimeInterval(-1) } ?? now
        let day = DateFormatter()
        day.setLocalizedDateFormatFromTemplate("MMM d")
        let full = DateFormatter()
        full.setLocalizedDateFormatFromTemplate("MMM d, yyyy")
        if cal.isDate(first, inSameDayAs: last) { return full.string(from: last) }
        return "\(day.string(from: first)) – \(full.string(from: last))"
    }
}

/// A static, larger take on the Insights bars for the image.
private struct CardChart: View {
    let slots: [Slot]
    let period: Period
    let now: Date
    let symbol: String

    var body: some View {
        GeometryReader { geo in
            let gutter: CGFloat = 80
            let axisH: CGFloat = 32
            let plotW = geo.size.width - gutter
            let plotH = geo.size.height - axisH
            let n = max(slots.count, 1)
            let slotW = plotW / CGFloat(n)
            let barW = max(2, min(44, slotW - 4))
            let yMax = ChartMath.niceMax(slots.map(\.spent).max() ?? 0)
            ZStack(alignment: .topLeading) {
                ForEach([0.0, 0.5], id: \.self) { f in
                    Rectangle().fill(ChartInk.grid).frame(width: plotW, height: 1.5).offset(y: plotH * CGFloat(f))
                    Text(ChartMath.axisMoney(yMax * (1 - f), symbol))
                        .font(.system(size: 18).monospacedDigit())
                        .foregroundStyle(CardInk.tertiary)
                        .frame(width: gutter - 14, alignment: .trailing)
                        .offset(x: plotW + 14, y: plotH * CGFloat(f) - 11)
                }
                Rectangle().fill(ChartInk.axis).frame(width: plotW, height: 1.5).offset(y: plotH)
                HStack(spacing: 0) {
                    ForEach(Array(slots.enumerated()), id: \.offset) { _, s in
                        ZStack(alignment: .bottom) {
                            if s.start > now {
                                Capsule().fill(Color.white.opacity(0.22)).frame(width: 3, height: 7).offset(y: -2)
                            } else if s.spent > 0 {
                                BarShape(width: barW, height: min(plotH, max(2, CGFloat(s.spent / yMax) * plotH)),
                                         radius: 6, fill: ChartInk.bar.opacity(0.9))
                            }
                        }
                        .frame(width: slotW, height: plotH, alignment: .bottom)
                    }
                }
                ForEach(ChartMath.xTicks(slots, period), id: \.index) { t in
                    Text(t.text)
                        .font(.system(size: 18))
                        .foregroundStyle(CardInk.tertiary)
                        .fixedSize()
                        .position(x: min(max((CGFloat(t.index) + 0.5) * slotW, 28), geo.size.width - 28), y: plotH + 20)
                }
            }
        }
    }
}
