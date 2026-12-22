import SwiftUI

struct RootView: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let L = model.layout
        let phase = model.phase
        let peeking = phase == .collapsed && model.peek != nil
        let notchW: CGFloat = phase == .sidebar ? Layout.sidebarW : (phase == .collapsed ? (peeking ? Layout.peekW : Layout.tabW) : 0)
        let notchH: CGFloat = phase == .sidebar ? L.sidebarH : (peeking ? Layout.peekH : Layout.tabH)
        let panelH: CGFloat? = phase == .settings ? Layout.settingsH : (phase == .insights ? Layout.insightsH : nil)
        let gear = L.gearCenter(panel: panelH)
        let notch = SideNotchShape(w: notchW, h: notchH, cy: Layout.tabCY)

        ZStack(alignment: .topLeading) {
            Color.clear

            if phase == .sidebar, let i = model.shownIndex, i < rowCount(L) {
                let row = model.rows[i]
                let card = L.cardRect(i, height: model.cardHeight(for: row))
                CardGroup(row: row, rect: card, sidebar: L.sidebarRect)
                    // Flatten card and corner fillets so they fade as one layer, without seams.
                    .compositingGroup()
                    .transition(grow(0.55, from: CGPoint(x: L.sidebarRect.minX, y: L.rowRect(i).midY)))
            }

            notch
                .fill(Color.panel)
                .frame(width: Layout.W, height: Layout.H)

            Circle()
                .fill(Color.white)
                .frame(width: 5, height: 5)
                .scaleEffect(phase == .collapsed && !peeking ? 1 : 0.2)
                .opacity(phase == .collapsed && !peeking ? 1 : 0)
                .position(x: Layout.W - Layout.tabW / 2 + 1, y: Layout.tabCY)
                .accessibilityHidden(true)

            // Clipped to the notch, so nothing shows outside the shape while it grows or shrinks.
            ZStack(alignment: .topLeading) {
                if peeking, let peek = model.peek {
                    PeekCard(peek: peek)
                        .position(x: Layout.W - Layout.peekW / 2, y: Layout.tabCY)
                        .transition(.opacity.animation(.easeOut(duration: 0.18).delay(reduceMotion ? 0 : 0.12)))
                }
                if phase == .sidebar {
                    SidebarContent(layout: L)
                        .compositingGroup()
                        .transition(grow(0.8, from: CGPoint(x: Layout.W, y: Layout.tabCY)))
                }
            }
            .frame(width: Layout.W, height: Layout.H, alignment: .topLeading)
            .clipShape(notch)

            if phase != .collapsed {
                GearButton(settingsOpen: phase == .settings)
                    .position(gear)
                    .transition(grow(0.3, from: gear))
            }

            if phase == .settings {
                let r = L.panelRect(height: Layout.settingsH)
                SettingsPanel()
                    .frame(width: r.width, height: r.height)
                    .position(x: r.midX, y: r.midY)
                    .transition(grow(0.08, from: gear))
            }

            if phase == .insights {
                let r = L.panelRect(height: Layout.insightsH)
                InsightsHost()
                    .frame(width: r.width, height: r.height)
                    .position(x: r.midX, y: r.midY)
                    .transition(grow(0.08, from: gear))
            }
        }
        .frame(width: Layout.W, height: Layout.H, alignment: .topLeading)
        .environment(\.colorScheme, .dark)
    }

    private func rowCount(_ L: Layout) -> Int { min(model.rows.count, L.n) }

    /// Each layer fills the window, so this scales around the element's own spot rather than the layer's centre.
    private func grow(_ scale: CGFloat, from p: CGPoint) -> AnyTransition {
        reduceMotion ? .opacity
            : .scale(scale: scale, anchor: UnitPoint(x: p.x / Layout.W, y: p.y / Layout.H)).combined(with: .opacity)
    }
}

/// Hosts the Insights panel with the model's data.
struct InsightsHost: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        let s = model.settings
        _ = model.insightsRev
        return InsightsPanel(insights: model.insights(for: s), rows: model.allRows(for: s), symbol: s.symbol,
                             mode: model.sampleHistory ? .live : s.mode, scanning: model.scanning,
                             period: Binding(get: { model.settings.period }, set: { model.setPeriod($0) }),
                             onClose: { model.closeInsights() })
            .frame(width: InsightsPanel.size.width, height: InsightsPanel.size.height)
    }
}

struct SidebarContent: View {
    @EnvironmentObject var model: AppModel
    let layout: Layout

    var body: some View {
        let s = model.settings
        ZStack(alignment: .topLeading) {
            SidebarHeader(total: model.total, symbol: s.symbol, label: model.periodLabel,
                          highlighted: model.headerHovered, onOpen: { model.openInsights() })
                .position(x: layout.headerRect.midX, y: layout.headerRect.midY)

            if model.rows.isEmpty {
                VStack(spacing: 6) {
                    if model.scanning {
                        ProgressView().controlSize(.small)
                    } else {
                        Image(systemName: "tray").font(.system(size: 15))
                    }
                    Text(model.scanning ? "Reading" : "No usage")
                        .font(.system(size: 10, weight: .medium))
                }
                .foregroundStyle(Color.dim)
                .position(x: layout.sidebarRect.midX, y: layout.headerRect.maxY + 32)
            }
            ForEach(Array(model.rows.enumerated()), id: \.element.id) { i, row in
                let r = layout.rowRect(i)
                RingView(row: row, index: i, display: s.ringDisplay, symbol: s.symbol,
                         highlighted: model.shownModel == row.id, pinned: model.pinned == row.id,
                         live: model.live.contains(row.id), pulse: model.pulses[row.id] ?? 0)
                    .frame(width: r.width, height: r.height)
                    .contentShape(Rectangle())
                    .onTapGesture { model.togglePin(row.id) }
                    .position(x: r.midX, y: r.midY)
            }
        }
    }
}

/// Total for the period; opens Insights.
struct SidebarHeader: View {
    let total: Double
    let symbol: String
    let label: String
    let highlighted: Bool
    let onOpen: () -> Void
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var started = false

    var body: some View {
        VStack(spacing: 1) {
            Text(Fmt.moneyShort(started ? total : 0, symbol))
                .font(.system(size: 15, weight: .bold))
                .contentTransition(.numericText())
                .lineLimit(1)
                .minimumScaleFactor(0.6)
                .foregroundStyle(.white)
            Text(label)
                .font(.system(size: 10))
                .foregroundStyle(Color.white.opacity(highlighted ? 0.85 : 0.6))
        }
        .padding(.horizontal, 4)
        .frame(width: Layout.sidebarW - 14, height: Layout.headerH - 4)
        .background(RoundedRectangle(cornerRadius: 14, style: .continuous).fill(Color.white.opacity(highlighted ? 0.1 : 0)))
        .frame(width: Layout.sidebarW, height: Layout.headerH)
        .contentShape(Rectangle())
        .onTapGesture(perform: onOpen)
        .onAppear {
            if reduceMotion { started = true } else { withAnimation(.easeOut(duration: 0.6)) { started = true } }
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("Total spend, \(label)")
        .accessibilityValue(Fmt.money(total, symbol))
        .accessibilityHint("Opens insights")
        .accessibilityAddTraits(.isButton)
        .accessibilityAction { onOpen() }
    }
}

struct RingView: View {
    let row: UsageRow
    let index: Int
    let display: RingDisplay
    let symbol: String
    let highlighted: Bool
    let pinned: Bool
    let live: Bool
    let pulse: Int

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @EnvironmentObject private var model: AppModel
    /// false until the opening sweep starts; values count up from zero.
    @State private var started = false

    private struct Halo { var scale: CGFloat = 1; var opacity: Double = 0 }

    var body: some View {
        let color = Palette.color(row.colorIndex)
        let over = row.fraction > 1
        VStack(spacing: 5) {
            ZStack {
                Circle().stroke(Color.white.opacity(0.1), lineWidth: 4)
                if highlighted {
                    // Glow only exists while highlighted, so idle rings skip the blur pass entirely.
                    progress(color)
                        .blur(radius: 5)
                        .opacity(0.65)
                        .transition(.opacity)
                }
                progress(color)
                if live && !reduceMotion {
                    // One ripple per arrival of new tokens; nothing runs between arrivals.
                    Circle()
                        .stroke(color, lineWidth: 2)
                        .keyframeAnimator(initialValue: Halo(), trigger: pulse) { c, v in
                            c.scaleEffect(v.scale).opacity(v.opacity)
                        } keyframes: { _ in
                            KeyframeTrack(\.scale) {
                                MoveKeyframe(1)
                                CubicKeyframe(1.5, duration: 0.9)
                            }
                            KeyframeTrack(\.opacity) {
                                MoveKeyframe(0.8)
                                CubicKeyframe(0, duration: 0.9)
                            }
                        }
                }
                Image(systemName: row.icon)
                    .font(.system(size: 16, weight: .semibold))
                    .foregroundStyle(.white)
                if pinned {
                    Circle().fill(color).frame(width: 7, height: 7)
                        .offset(x: 17, y: -17)
                        .transition(.scale.combined(with: .opacity))
                }
                if live {
                    Circle().fill(Color.white).frame(width: 6, height: 6)
                        .overlay(Circle().stroke(Color.panel, lineWidth: 1.5).frame(width: 9, height: 9))
                        .offset(x: -16, y: -16)
                        .transition(.scale.combined(with: .opacity))
                }
            }
            .frame(width: 44, height: 44)
            .scaleEffect(highlighted ? 1.07 : 1)

            label
                .foregroundStyle(over ? Color.statusRed : .white.opacity(0.85))
                .lineLimit(1)
                .minimumScaleFactor(0.7)
        }
        .animation(AppModel.spring, value: row.fraction)
        .animation(AppModel.hoverSpring, value: highlighted)
        .onAppear {
            if reduceMotion { started = true; return }
            withAnimation(.easeOut(duration: 0.7).delay(0.03 * Double(index))) { started = true }
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(accessibilityText)
        .accessibilityAddTraits(.isButton)
        .accessibilityAction { model.togglePin(row.id) }
    }

    private var accessibilityText: String {
        var t = "\(row.name), \(Fmt.money(row.spent, symbol)) spent"
        if row.budget > 0 { t += ", \(Fmt.percent(row.fraction)) of budget" }
        if live { t += ", active now" }
        if pinned { t += ", pinned" }
        return t
    }

    private func progress(_ color: Color) -> some View {
        Circle()
            .trim(from: 0, to: max(0.001, min(started ? row.fraction : 0, 1)))
            .stroke(color, style: StrokeStyle(lineWidth: 4, lineCap: .round))
            .rotationEffect(.degrees(-90))
    }

    @ViewBuilder private var label: some View {
        let k: Double = started ? 1 : 0
        switch display {
        case .percent:
            Text(Fmt.percent(row.fraction * k))
                .font(.system(size: 12, weight: .semibold))
                .contentTransition(.numericText())
        case .moneyAndPercent:
            VStack(spacing: 0) {
                Text(Fmt.moneyShort(row.spent * k, symbol)).font(.system(size: 11, weight: .semibold))
                Text(Fmt.percent(row.fraction * k)).font(.system(size: 9, weight: .medium)).opacity(0.6)
            }
            .contentTransition(.numericText())
        case .tokens:
            Text(Fmt.tokens(row.usage.total.total * k))
                .font(.system(size: 12, weight: .semibold))
                .contentTransition(.numericText())
        }
    }
}

/// The hover card that slides out of the sidebar, joined to it with concave corners.
struct CardGroup: View {
    @EnvironmentObject var model: AppModel
    let row: UsageRow
    let rect: CGRect
    let sidebar: CGRect

    var body: some View {
        let s = Layout.joinR
        let r = Layout.cornerR
        ZStack(alignment: .topLeading) {
            if rect.minY > sidebar.minY {
                InverseCorner(bottom: true)
                    .fill(Color.panel)
                    .frame(width: s, height: s)
                    .position(x: sidebar.minX - s / 2 + 0.5, y: rect.minY - s / 2 + 0.5)
            } else {
                Color.panel.frame(width: r, height: r).position(x: sidebar.minX + r / 2, y: rect.minY + r / 2)
            }
            if rect.maxY < sidebar.maxY {
                InverseCorner(bottom: false)
                    .fill(Color.panel)
                    .frame(width: s, height: s)
                    .position(x: sidebar.minX - s / 2 + 0.5, y: rect.maxY + s / 2 - 0.5)
            } else {
                Color.panel.frame(width: r, height: r).position(x: sidebar.minX + r / 2, y: rect.maxY - r / 2)
            }
            UsageCard(row: row)
                .frame(width: rect.width, height: rect.height)
                .position(x: rect.midX, y: rect.midY)
        }
    }
}

struct UsageCard: View {
    @EnvironmentObject var model: AppModel
    let row: UsageRow

    var body: some View {
        let symbol = model.settings.symbol
        let color = Palette.color(row.colorIndex)
        let isPinned = model.pinned == row.id
        let ins = model.insights(for: model.settings)
        let bars = ins.hasHistory ? ins.history(of: row.id) : []
        let showBars = bars.contains { $0 > 0 }
        ZStack(alignment: .topLeading) {
            RoundedRectangle(cornerRadius: 22, style: .continuous).fill(Color.panel)
            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 6) {
                    Text(row.name)
                        .font(.system(size: 13, weight: .medium))
                        .foregroundStyle(.white.opacity(0.92))
                        .lineLimit(1)
                        .truncationMode(.tail)
                    Spacer(minLength: 4)
                    Button { model.togglePin(row.id) } label: {
                        Image(systemName: isPinned ? "pin.fill" : "pin")
                            .font(.system(size: 11, weight: .semibold))
                            .rotationEffect(.degrees(45))
                            .foregroundStyle(isPinned ? color : Color.white.opacity(0.4))
                            .frame(width: 20, height: 20)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .help(isPinned ? "Unpin" : "Keep this open")
                    .accessibilityLabel(isPinned ? "Unpin \(row.name)" : "Pin \(row.name)")
                }
                HStack(alignment: .firstTextBaseline, spacing: 16) {
                    stat(Fmt.money(row.spent, symbol), "Spent", primary: true)
                    stat(Fmt.money(abs(row.left), symbol), row.left >= 0 ? "Left" : "Over", primary: false)
                }
                if showBars {
                    SparkBars(values: bars, color: color)
                        .frame(height: 20)
                        .accessibilityElement()
                        .accessibilityLabel("Spend history for the period")
                    if let line = forecastLine(ins, symbol) {
                        Text(line)
                            .font(.system(size: 11))
                            .foregroundStyle(Color.dim)
                            .lineLimit(1)
                            .minimumScaleFactor(0.8)
                    }
                }
            }
            .padding(.leading, 18)
            .padding(.trailing, Layout.cardOverlap + 10)
            .padding(.vertical, 12)
        }
    }

    private func forecastLine(_ ins: Insights, _ symbol: String) -> String? {
        guard let kind = ins.forecast?.kind, let v = ins.forecastByModel[row.id], v > 0 else { return nil }
        let m = Fmt.moneyShort(v, symbol)
        switch kind {
        case .endOfDay: return "On pace for \(m) today"
        case .per30Days: return "≈ \(m) / 30 days"
        case .perDay: return "≈ \(m) / day"
        }
    }

    private func stat(_ value: String, _ label: String, primary: Bool) -> some View {
        VStack(alignment: .leading, spacing: 1) {
            Text(value)
                .font(.system(size: 22, weight: primary ? .semibold : .regular))
                .foregroundStyle(.white.opacity(primary ? 1 : 0.8))
                .contentTransition(.numericText())
                .lineLimit(1)
                .minimumScaleFactor(0.6)
            Text(label)
                .font(.system(size: 11))
                .foregroundStyle(label == "Over" ? Color.statusRed : Color.dim)
        }
    }
}

struct GearButton: View {
    @EnvironmentObject var model: AppModel
    let settingsOpen: Bool

    var body: some View {
        Button {
            if settingsOpen { model.closeSettings() } else { model.openSettings() }
        } label: {
            ZStack {
                Circle().fill(Color.panel)
                Circle().strokeBorder(Color.white.opacity(0.08), lineWidth: 1)
                Image(systemName: "gearshape")
                    .font(.system(size: 17, weight: .medium))
                    .foregroundStyle(.white)
                    .rotationEffect(.degrees(settingsOpen ? 90 : 0))
            }
            .frame(width: Layout.gearD, height: Layout.gearD)
            .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .help(settingsOpen ? "Close settings" : "Settings")
        .accessibilityLabel(settingsOpen ? "Close settings" : "Settings")
    }
}
