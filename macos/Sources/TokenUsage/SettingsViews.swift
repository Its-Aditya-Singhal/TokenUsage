import SwiftUI
import ServiceManagement

struct SettingsPanel: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 28, style: .continuous).fill(Color.panel)
            RoundedRectangle(cornerRadius: 28, style: .continuous).strokeBorder(Color.white.opacity(0.06), lineWidth: 1)
            VStack(spacing: 0) {
                header
                    .padding(.horizontal, 20)
                    .padding(.top, 18)
                    .padding(.bottom, 12)
                ScrollView(.vertical, showsIndicators: false) {
                    Group {
                        switch model.settingsTab {
                        case .sidebar: SidebarTab()
                        case .costs: TokenCostsTab()
                        }
                    }
                    .padding(.horizontal, 20)
                    .padding(.bottom, 12)
                }
                Button { model.saveChanges() } label: {
                    Text(model.draft == model.settings ? "Saved" : "Save changes")
                        .font(.system(size: 13, weight: .medium))
                        .foregroundStyle(.black)
                        .frame(maxWidth: .infinity)
                        .frame(height: 38)
                        .background(Capsule().fill(Color.white.opacity(model.draft == model.settings ? 0.75 : 0.96)))
                        .contentShape(Capsule())
                }
                .buttonStyle(.plain)
                .keyboardShortcut(.defaultAction)
                .padding(.horizontal, 20)
                .padding(.bottom, 18)
                .padding(.top, 4)
            }
        }
        .foregroundStyle(.white)
    }

    private var header: some View {
        HStack(spacing: 14) {
            tabButton("Sidebar", .sidebar)
            tabButton("Token costs", .costs)
            Spacer()
            Button { model.closeSettings() } label: {
                Image(systemName: "xmark")
                    .font(.system(size: 9, weight: .bold))
                    .foregroundStyle(.white.opacity(0.7))
                    .frame(width: 22, height: 22)
                    .background(Circle().fill(Color.white.opacity(0.1)))
                    .contentShape(Circle())
            }
            .buttonStyle(.plain)
            .keyboardShortcut(.cancelAction)
        }
    }

    private func tabButton(_ title: String, _ tab: AppModel.SettingsTab) -> some View {
        Button {
            withAnimation(.easeInOut(duration: 0.18)) { model.settingsTab = tab }
        } label: {
            Text(title)
                .font(.system(size: 13, weight: .medium))
                .foregroundStyle(model.settingsTab == tab ? Color.white : Color.white.opacity(0.6))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}

// MARK: - Sidebar tab

struct SidebarTab: View {
    @EnvironmentObject var model: AppModel
    @State private var openAtLogin = SMAppService.mainApp.status == .enabled

    var body: some View {
        let d = model.draft
        VStack(alignment: .leading, spacing: 14) {
            section("Show on the rings") {
                PillPicker(selection: $model.draft.ringDisplay, options: [
                    (.percent, "Percent"), (.moneyAndPercent, "\(d.symbol) and %"), (.tokens, "Tokens"),
                ])
            }
            section("Usage data") {
                PillPicker(selection: $model.draft.mode, options: DataMode.allCases.map { ($0, $0.title) })
            }
            section(d.mode == .demo ? "Demo period" : "Period") {
                PillPicker(selection: $model.draft.period, options: Period.allCases.map { ($0, $0.title) })
            }
            section("Currency") {
                PillPicker(selection: $model.draft.currency,
                           options: CurrencyOption.all.map { ($0.code, "\($0.symbol) \($0.code)") })
            }
            section("Screen") {
                PillPicker(selection: $model.draft.screen, options: ScreenChoice.allCases.map { ($0, $0.title) })
            }
            Text(note)
                .font(.system(size: 11.5))
                .foregroundStyle(Color.white.opacity(0.6))
                .fixedSize(horizontal: false, vertical: true)
                .lineSpacing(2)

            VStack(spacing: 7) {
                toggleRow("Budget alerts", isOn: $model.draft.alerts)
                toggleRow("Shortcut", isOn: $model.draft.hotkey) {
                    Text("⌃⌥⌘T")
                        .font(.system(size: 10.5, weight: .medium))
                        .foregroundStyle(Color.white.opacity(0.7))
                        .padding(.horizontal, 6)
                        .frame(height: 18)
                        .background(RoundedRectangle(cornerRadius: 5, style: .continuous).fill(Color.white.opacity(0.1)))
                }
                if model.hotkeyConflict && model.settings.hotkey {
                    Text("Shortcut is used by another app")
                        .font(.system(size: 10.5))
                        .foregroundStyle(Color.statusRed)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                toggleRow("Open at login", isOn: $openAtLogin)
                    .onChange(of: openAtLogin) { _, on in
                        do {
                            if on { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
                        } catch {
                            openAtLogin = SMAppService.mainApp.status == .enabled
                        }
                    }
                Button("Quit Token Usage") { NSApp.terminate(nil) }
                    .buttonStyle(.plain)
                    .font(.system(size: 11.5, weight: .medium))
                    .foregroundStyle(Color.white.opacity(0.75))
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.top, 3)
            }
            .padding(.top, 2)
        }
    }

    private func toggleRow<Extra: View>(_ title: String, isOn: Binding<Bool>, @ViewBuilder extra: () -> Extra = { EmptyView() }) -> some View {
        HStack(spacing: 8) {
            Text(title)
                .font(.system(size: 11.5))
                .foregroundStyle(Color.white.opacity(0.6))
            extra()
            Spacer()
            Toggle(title, isOn: isOn)
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.mini)
        }
        .frame(height: 18)
    }

    private var note: String {
        let d = model.draft
        switch d.mode {
        case .demo:
            return "Sample token usage with \(Int(d.demoMultiplier))× example rates. Each ring shows the share of its model's token budget used."
        case .manual:
            return "Enter your token counts under Token costs → Edit rates and token mix. Each ring shows the share of its model's budget used."
        case .live:
            var s = "Reads Claude Code and Codex logs on this Mac and prices them at API list rates. Each ring shows the share of its model's budget used."
            if model.scanning {
                s += "\nScanning logs…"
            } else if let t = model.lastScan {
                let f = DateFormatter()
                f.timeStyle = .short
                s += "\nUpdated \(f.string(from: t)) · \(model.requestCount.formatted()) requests in \(model.lastScanFiles) logs."
            }
            return s
        }
    }

    private func section<C: View>(_ title: String, @ViewBuilder _ content: () -> C) -> some View {
        VStack(alignment: .leading, spacing: 7) {
            Text(title).font(.system(size: 11.5)).foregroundStyle(Color.white.opacity(0.6))
            content()
        }
    }
}

struct PillPicker<T: Hashable>: View {
    @Binding var selection: T
    let options: [(T, String)]
    @Namespace private var ns

    var body: some View {
        HStack(spacing: 2) {
            ForEach(options.indices, id: \.self) { i in
                let value = options[i].0
                let selected = selection == value
                Button {
                    withAnimation(.spring(response: 0.3, dampingFraction: 0.85)) { selection = value }
                } label: {
                    Text(options[i].1)
                        .font(.system(size: 12, weight: selected ? .semibold : .regular))
                        .foregroundStyle(selected ? Color.white : Color.white.opacity(0.6))
                        .lineLimit(1)
                        .minimumScaleFactor(0.8)
                        .frame(maxWidth: .infinity)
                        .frame(height: 28)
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
            }
        }
        .padding(3)
        .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(Color.faint))
    }
}

// MARK: - Token costs tab

struct TokenCostsTab: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        let d = model.draft
        let rows = model.allRows(for: d)
        let spent = rows.reduce(0) { $0 + $1.spent }
        let budget = rows.reduce(0) { $0 + $1.budget }
        VStack(alignment: .leading, spacing: 12) {
            Grid(alignment: .leading, horizontalSpacing: 10, verticalSpacing: 9) {
                GridRow {
                    Text("Model")
                    Text("Used").gridColumnAlignment(.trailing)
                    Text("Spent").gridColumnAlignment(.trailing)
                    Text("Left").gridColumnAlignment(.trailing)
                }
                .font(.system(size: 11))
                .foregroundStyle(Color.white.opacity(0.6))

                ForEach(rows) { r in
                    GridRow {
                        HStack(spacing: 7) {
                            ModelBadge(icon: r.icon, colorIndex: r.colorIndex)
                            Text(r.name).lineLimit(1).truncationMode(.tail)
                        }
                        Text(Fmt.percent(r.fraction)).foregroundStyle(.white.opacity(0.7))
                        Text(Fmt.money(r.spent, d.symbol))
                        Text(Fmt.money(r.left, d.symbol)).foregroundStyle(r.left < 0 ? Color.statusRed : .white)
                    }
                    .font(.system(size: 12))
                }
                if rows.isEmpty {
                    Text(model.scanning ? "Reading logs…" : "No usage in this period.")
                        .font(.system(size: 12))
                        .foregroundStyle(Color.dim)
                }
                Divider().overlay(Color.white.opacity(0.08))
                GridRow {
                    Text("Total").fontWeight(.semibold)
                    Text(Fmt.percent(budget > 0 ? spent / budget : 0)).foregroundStyle(.white.opacity(0.7))
                    Text(Fmt.money(spent, d.symbol)).fontWeight(.semibold)
                    Text(Fmt.money(budget - spent, d.symbol)).fontWeight(.semibold)
                }
                .font(.system(size: 12))
            }
            .monospacedDigit()

            Text(estimateNote(d))
                .font(.system(size: 11))
                .foregroundStyle(Color.white.opacity(0.6))
                .fixedSize(horizontal: false, vertical: true)

            Disclosure(title: "Token usage and unit prices", isOpen: $model.showUsageDetails) {
                UsageDetails(rows: rows, symbol: d.symbol)
            }
            Disclosure(title: "Edit rates and token mix", isOpen: $model.showEditRates) {
                RateEditor()
            }
        }
        .foregroundStyle(.white)
    }

    private func estimateNote(_ d: Settings) -> String {
        switch d.mode {
        case .demo: return "Demo estimates use \(Int(d.demoMultiplier))x example rates by default."
        case .manual: return "Manual estimates use the rates below for the token counts you enter."
        case .live: return "Live estimates use API list prices (USD) for \(d.period.title.lowercased()). Subscriptions are billed differently; budgets are per 30 days."
        }
    }
}

struct ModelBadge: View {
    let icon: String
    let colorIndex: Int
    var body: some View {
        ZStack {
            Circle().fill(Palette.color(colorIndex).opacity(0.9))
            Image(systemName: icon).font(.system(size: 7, weight: .bold)).foregroundStyle(.black)
        }
        .frame(width: 14, height: 14)
    }
}

struct Disclosure<Content: View>: View {
    let title: String
    @Binding var isOpen: Bool
    @ViewBuilder let content: () -> Content

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Divider().overlay(Color.white.opacity(0.08))
            Button {
                withAnimation(.spring(response: 0.32, dampingFraction: 0.86)) { isOpen.toggle() }
            } label: {
                HStack(spacing: 8) {
                    Image(systemName: "play.fill")
                        .font(.system(size: 7))
                        .rotationEffect(.degrees(isOpen ? 90 : 0))
                    Text(title).font(.system(size: 12))
                    Spacer()
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            if isOpen {
                content().transition(.opacity.combined(with: .move(edge: .top)))
            }
        }
    }
}

struct UsageDetails: View {
    let rows: [UsageRow]
    let symbol: String

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            if rows.isEmpty {
                Text("No usage.").font(.system(size: 11)).foregroundStyle(Color.dim)
            }
            ForEach(rows) { r in
                let t = r.usage.total
                VStack(alignment: .leading, spacing: 4) {
                    HStack(spacing: 6) {
                        ModelBadge(icon: r.icon, colorIndex: r.colorIndex)
                        Text(r.name).font(.system(size: 12, weight: .medium))
                        Spacer()
                        if r.requests > 0 {
                            Text("\(r.requests.formatted()) requests").font(.system(size: 10)).foregroundStyle(Color.dim)
                        }
                    }
                    Grid(alignment: .leading, horizontalSpacing: 8, verticalSpacing: 2) {
                        GridRow {
                            Text("")
                            Text("Input"); Text("Cache write"); Text("Cache hit"); Text("Output")
                        }
                        .foregroundStyle(Color.white.opacity(0.6))
                        GridRow {
                            Text("Tokens").foregroundStyle(Color.white.opacity(0.6))
                            Text(Fmt.tokens(t.input)); Text(Fmt.tokens(t.cacheWrite))
                            Text(Fmt.tokens(t.cacheRead)); Text(Fmt.tokens(t.output))
                        }
                        GridRow {
                            Text("$/MTok").foregroundStyle(Color.white.opacity(0.6))
                            Text(Fmt.rate(r.rates.input)); Text(Fmt.rate(r.rates.cacheWrite5m))
                            Text(Fmt.rate(r.rates.cacheRead)); Text(Fmt.rate(r.rates.output))
                        }
                    }
                    .font(.system(size: 10.5))
                    .monospacedDigit()
                    if !r.hasRates {
                        Text("No price set for this model yet. Add it below.")
                            .font(.system(size: 10)).foregroundStyle(Color(red: 1, green: 0.7, blue: 0.35))
                    }
                }
            }
        }
    }
}

struct RateEditor: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        let d = model.draft
        VStack(alignment: .leading, spacing: 14) {
            if d.mode == .demo {
                HStack {
                    Text("Demo rate multiplier").font(.system(size: 11)).foregroundStyle(Color.dim)
                    Spacer()
                    NumberField(label: nil, value: $model.draft.demoMultiplier, suffix: "×").frame(width: 70)
                }
            }
            if d.currency != "USD" {
                HStack {
                    Text("1 USD in \(d.currency)").font(.system(size: 11)).foregroundStyle(Color.dim)
                    Spacer()
                    NumberField(label: nil, value: Binding(
                        get: { model.draft.fx[d.currency] ?? 1 },
                        set: { model.draft.fx[d.currency] = $0 }), suffix: nil).frame(width: 90)
                }
            }
            ForEach(model.editableModelIDs(d), id: \.self) { id in
                ModelEditor(id: id, demo: d.mode == .demo, manual: d.mode == .manual)
            }
            Text("Rates are USD per million tokens. Cache write is the 5-minute rate; 1h writes and long-context surcharges keep their list prices.")
                .font(.system(size: 10))
                .foregroundStyle(Color.white.opacity(0.6))
                .fixedSize(horizontal: false, vertical: true)
        }
    }
}

struct ModelEditor: View {
    @EnvironmentObject var model: AppModel
    let id: String
    let demo: Bool
    let manual: Bool

    private var binding: Binding<ModelPricing>? {
        if demo {
            guard let i = model.draft.demoModels.firstIndex(where: { $0.id == id }) else { return nil }
            return $model.draft.demoModels[i]
        }
        guard let i = model.draft.models.firstIndex(where: { $0.id == id }) else { return nil }
        return $model.draft.models[i]
    }

    var body: some View {
        if let m = binding {
            VStack(alignment: .leading, spacing: 8) {
                HStack(spacing: 7) {
                    ModelBadge(icon: m.wrappedValue.icon, colorIndex: m.wrappedValue.colorIndex)
                    Text(m.wrappedValue.name).font(.system(size: 12, weight: .medium)).lineLimit(1)
                    Spacer()
                    if !demo {
                        Toggle("Show", isOn: m.visible)
                            .toggleStyle(.switch)
                            .controlSize(.mini)
                            .font(.system(size: 10))
                            .foregroundStyle(Color.dim)
                    }
                }
                HStack(spacing: 6) {
                    NumberField(label: "Input", value: m.rates.input)
                    NumberField(label: "Cache write", value: m.rates.cacheWrite5m)
                    NumberField(label: "Cache hit", value: m.rates.cacheRead)
                    NumberField(label: "Output", value: m.rates.output)
                }
                HStack(spacing: 6) {
                    NumberField(label: demo ? "Budget / 30 days" : "Budget / 30 days (USD)", value: m.monthlyBudget)
                    if manual {
                        NumberField(label: "Input tokens", value: tokens(\.input))
                        NumberField(label: "Output tokens", value: tokens(\.output))
                    }
                }
                if manual {
                    HStack(spacing: 6) {
                        NumberField(label: "Cache write tokens", value: tokens(\.cacheWrite5m))
                        NumberField(label: "Cache hit tokens", value: tokens(\.cacheRead))
                    }
                }
            }
            .padding(10)
            .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(Color.white.opacity(0.04)))
        }
    }

    private func tokens(_ kp: WritableKeyPath<TokenBucket, Double>) -> Binding<Double> {
        Binding(
            get: { model.draft.manualTokens[id]?[keyPath: kp] ?? 0 },
            set: { model.draft.manualTokens[id, default: TokenBucket()][keyPath: kp] = $0 })
    }
}

struct NumberField: View {
    let label: String?
    @Binding var value: Double
    var suffix: String? = nil

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            if let label {
                Text(label).font(.system(size: 9.5)).foregroundStyle(Color.white.opacity(0.6)).lineLimit(1)
            }
            HStack(spacing: 2) {
                TextField("", value: $value, format: .number.precision(.fractionLength(0...4)))
                    .textFieldStyle(.plain)
                    .font(.system(size: 11.5).monospacedDigit())
                if let suffix { Text(suffix).font(.system(size: 11)).foregroundStyle(Color.dim) }
            }
            .padding(.horizontal, 7)
            .frame(height: 24)
            .background(RoundedRectangle(cornerRadius: 7, style: .continuous).fill(Color.white.opacity(0.08)))
        }
    }
}
