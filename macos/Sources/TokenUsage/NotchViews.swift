import SwiftUI

/// A notch that grows out of the screen's right edge, with concave flares where it meets the edge.
struct SideNotchShape: Shape {
    var w: CGFloat
    var h: CGFloat
    let cy: CGFloat

    var animatableData: AnimatablePair<CGFloat, CGFloat> {
        get { AnimatablePair(w, h) }
        set { w = newValue.first; h = newValue.second }
    }

    func path(in rect: CGRect) -> Path {
        var p = Path()
        guard w > 0.5, h > 0.5 else { return p }
        let right = rect.maxX
        let left = right - w
        let top = cy - h / 2
        let bottom = cy + h / 2
        let f = min(12, w * 0.45, h * 0.2)
        let r = max(0, min(24, w - f, h / 2))
        p.move(to: CGPoint(x: right, y: top - f))
        p.addQuadCurve(to: CGPoint(x: right - f, y: top), control: CGPoint(x: right, y: top))
        p.addLine(to: CGPoint(x: left + r, y: top))
        p.addArc(tangent1End: CGPoint(x: left, y: top), tangent2End: CGPoint(x: left, y: top + r), radius: r)
        p.addLine(to: CGPoint(x: left, y: bottom - r))
        p.addArc(tangent1End: CGPoint(x: left, y: bottom), tangent2End: CGPoint(x: left + r, y: bottom), radius: r)
        p.addLine(to: CGPoint(x: right - f, y: bottom))
        p.addQuadCurve(to: CGPoint(x: right, y: bottom + f), control: CGPoint(x: right, y: bottom))
        p.closeSubpath()
        return p
    }
}

/// Fills the corner between two joined shapes with a concave curve.
struct InverseCorner: Shape {
    /// true: filled corner is at the bottom-right; false: top-right.
    let bottom: Bool

    func path(in r: CGRect) -> Path {
        var p = Path()
        if bottom {
            p.move(to: CGPoint(x: r.maxX, y: r.minY))
            p.addLine(to: CGPoint(x: r.maxX, y: r.maxY))
            p.addLine(to: CGPoint(x: r.minX, y: r.maxY))
            p.addQuadCurve(to: CGPoint(x: r.maxX, y: r.minY), control: CGPoint(x: r.maxX, y: r.maxY))
        } else {
            p.move(to: CGPoint(x: r.maxX, y: r.maxY))
            p.addLine(to: CGPoint(x: r.maxX, y: r.minY))
            p.addLine(to: CGPoint(x: r.minX, y: r.minY))
            p.addQuadCurve(to: CGPoint(x: r.maxX, y: r.maxY), control: CGPoint(x: r.maxX, y: r.minY))
        }
        p.closeSubpath()
        return p
    }
}

struct RootView: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        let L = model.layout
        let phase = model.phase
        let notchW: CGFloat = phase == .sidebar ? Layout.sidebarW : (phase == .collapsed ? Layout.tabW : 0)
        let notchH: CGFloat = phase == .sidebar ? L.sidebarH : Layout.tabH

        ZStack(alignment: .topLeading) {
            Color.clear

            if phase == .sidebar, let i = model.shownIndex, i < Layout.maxRows {
                CardGroup(row: model.rows[i], rect: L.cardRect(i), sidebarLeft: L.sidebarRect.minX)
                    // Flatten card and corner fillets so they fade as one layer, without seams.
                    .compositingGroup()
                    .transition(.scale(scale: 0.55, anchor: .trailing).combined(with: .opacity))
            }

            SideNotchShape(w: notchW, h: notchH, cy: Layout.tabCY)
                .fill(Color.panel)
                .frame(width: Layout.W, height: Layout.H)

            Circle()
                .fill(Color.white)
                .frame(width: 5, height: 5)
                .position(x: Layout.W - Layout.tabW / 2 + 1, y: Layout.tabCY)
                .opacity(phase == .collapsed ? 1 : 0)
                .scaleEffect(phase == .collapsed ? 1 : 0.2)

            if phase == .sidebar {
                SidebarRings(layout: L)
                    .compositingGroup()
                    .transition(.opacity.combined(with: .scale(scale: 0.8, anchor: .trailing)))
            }

            if phase != .collapsed {
                GearButton(settingsOpen: phase == .settings)
                    .position(L.gearCenter(settings: phase == .settings))
                    .transition(.scale(scale: 0.3).combined(with: .opacity))
            }

            if phase == .settings {
                let r = L.settingsRect
                SettingsPanel()
                    .frame(width: r.width, height: r.height)
                    .position(x: r.midX, y: r.midY)
                    .transition(.scale(scale: 0.08, anchor: .bottomTrailing).combined(with: .opacity))
            }
        }
        .frame(width: Layout.W, height: Layout.H, alignment: .topLeading)
        .environment(\.colorScheme, .dark)
    }
}

struct SidebarRings: View {
    @EnvironmentObject var model: AppModel
    let layout: Layout

    var body: some View {
        let s = model.settings
        ZStack(alignment: .topLeading) {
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
                .position(x: layout.sidebarRect.midX, y: layout.sidebarRect.midY)
            }
            ForEach(Array(model.rows.prefix(Layout.maxRows).enumerated()), id: \.element.id) { i, row in
                let r = layout.rowRect(i)
                RingView(row: row, display: s.ringDisplay, symbol: s.symbol,
                         highlighted: model.shownModel == row.id, pinned: model.pinned == row.id)
                    .frame(width: r.width, height: r.height)
                    .contentShape(Rectangle())
                    .onTapGesture { model.togglePin(row.id) }
                    .position(x: r.midX, y: r.midY)
            }
        }
    }
}

struct RingView: View {
    let row: UsageRow
    let display: RingDisplay
    let symbol: String
    let highlighted: Bool
    let pinned: Bool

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
                Image(systemName: row.icon)
                    .font(.system(size: 16, weight: .semibold))
                    .foregroundStyle(.white)
                if pinned {
                    Circle().fill(color).frame(width: 7, height: 7)
                        .offset(x: 17, y: -17)
                }
            }
            .frame(width: 44, height: 44)
            .scaleEffect(highlighted ? 1.07 : 1)

            label
                .foregroundStyle(over ? Color(red: 1, green: 0.45, blue: 0.45) : .white.opacity(0.85))
                .lineLimit(1)
                .minimumScaleFactor(0.7)
        }
        .animation(AppModel.spring, value: row.fraction)
        .animation(AppModel.hoverSpring, value: highlighted)
    }

    private func progress(_ color: Color) -> some View {
        Circle()
            .trim(from: 0, to: max(0.001, min(row.fraction, 1)))
            .stroke(color, style: StrokeStyle(lineWidth: 4, lineCap: .round))
            .rotationEffect(.degrees(-90))
    }

    @ViewBuilder private var label: some View {
        switch display {
        case .percent:
            Text(Fmt.percent(row.fraction))
                .font(.system(size: 12, weight: .semibold))
                .contentTransition(.numericText())
        case .moneyAndPercent:
            VStack(spacing: 0) {
                Text(Fmt.moneyShort(row.spent, symbol)).font(.system(size: 11, weight: .semibold))
                Text(Fmt.percent(row.fraction)).font(.system(size: 9, weight: .medium)).opacity(0.6)
            }
            .contentTransition(.numericText())
        case .tokens:
            Text(Fmt.tokens(row.usage.total.total))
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
    let sidebarLeft: CGFloat

    var body: some View {
        let s: CGFloat = 14
        ZStack(alignment: .topLeading) {
            InverseCorner(bottom: true)
                .fill(Color.panel)
                .frame(width: s, height: s)
                .position(x: sidebarLeft - s / 2 + 0.5, y: rect.minY - s / 2 + 0.5)
            InverseCorner(bottom: false)
                .fill(Color.panel)
                .frame(width: s, height: s)
                .position(x: sidebarLeft - s / 2 + 0.5, y: rect.maxY + s / 2 - 0.5)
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
        ZStack(alignment: .topLeading) {
            RoundedRectangle(cornerRadius: 22, style: .continuous).fill(Color.panel)
            VStack(alignment: .leading, spacing: 7) {
                HStack(spacing: 6) {
                    Text(row.name)
                        .font(.system(size: 13, weight: .medium))
                        .foregroundStyle(.white.opacity(0.92))
                        .lineLimit(1)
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
                }
                HStack(alignment: .firstTextBaseline, spacing: 16) {
                    stat(Fmt.money(row.spent, symbol), "Spent", primary: true)
                    stat(Fmt.money(abs(row.left), symbol), row.left >= 0 ? "Left" : "Over", primary: false)
                }
            }
            .padding(.leading, 18)
            .padding(.trailing, Layout.cardOverlap + 10)
            .padding(.vertical, 13)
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
                .foregroundStyle(label == "Over" ? Color(red: 1, green: 0.45, blue: 0.45) : Color.dim)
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
    }
}
