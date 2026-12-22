import AppKit
import SwiftUI

/// Renders README screenshots: `TOKENUSAGE_SNAPSHOT=/some/dir TokenUsage` writes one transparent 2x PNG
/// per UI state and quits. It uses sample token counts (Manual mode) in a throwaway settings store,
/// so it never reads your logs or changes your settings.
@MainActor
final class Snapshotter {
    let model: AppModel
    let dir: URL
    private var window: NSWindow!
    private var host: NSHostingView<AnyView>!

    init(model: AppModel, dir: String) {
        self.model = model
        self.dir = URL(fileURLWithPath: dir)
    }

    /// Sample spend over the last 30 days, in USD, against the default $100 budget per model.
    private static let sample: [(id: String, dollars: Double)] = [
        ("gpt-6.3-astra", 118.40),
        ("claude-opus-5-5", 71.60),
        ("claude-sonnet-5-5", 41.75),
        ("claude-fable-5-2", 26.90),
        ("claude-haiku-5-5", 8.35),
    ]

    func run() {
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        host = NSHostingView(rootView: AnyView(RootView().environmentObject(model)))
        host.frame = NSRect(x: 0, y: 0, width: Layout.W, height: Layout.H)
        window = NSWindow(contentRect: host.frame, styleMask: [.borderless], backing: .buffered, defer: false)
        window.isOpaque = false
        window.backgroundColor = .clear
        window.contentView = host
        window.setFrameOrigin(NSPoint(x: -5000, y: -5000))
        window.orderFrontRegardless()

        model.sampleHistory = true
        model.draft.mode = .manual
        model.draft.period = .month
        apply(Self.sample)
        model.saveChanges()

        let rows = model.rows
        func display(_ d: RingDisplay) -> () -> Void {
            { self.model.draft.ringDisplay = d; self.model.saveChanges() }
        }
        func calm() {
            model.hovered = nil
            model.pinned = nil
            model.headerHovered = false
        }
        var steps: [Step] = [
            Step("collapsed") { self.model.phase = .collapsed },
            Step("sidebar") { self.model.phase = .sidebar },
            Step("header-hover") { self.model.headerHovered = true },
            Step("hover") { self.model.headerHovered = false; self.model.hovered = rows.dropFirst().first?.id },
            Step("hover-over-budget") { self.model.hovered = rows.first?.id },
            Step("pinned") { calm(); self.model.pinned = rows.dropFirst(2).first?.id },
            Step("live-ring") {
                calm()
                self.model.simulateLive(Set(rows.prefix(2).map(\.id)))
            },
            Step("live-pulse", wait: 0.25) { if let id = rows.first?.id { self.model.simulatePulse(id) } },
            Step("money") { calm(); self.model.simulateLive([]); display(.moneyAndPercent)() },
            Step("tokens", display(.tokens)),
            Step("peek-alert") {
                display(.percent)()
                self.model.phase = .collapsed
                self.model.showPeek(Peek(title: "Sonnet 5.5 passed 80% of its budget", detail: "$81 of $100 in 30 days",
                                         icon: "asterisk", colorIndex: 1, opensInsights: true))
            },
            Step("peek-welcome") {
                self.model.hidePeek()
                self.model.showPeek(Peek(title: "Your token spend lives here", detail: "Point here to open it",
                                         icon: "chart.bar.fill", colorIndex: nil, opensInsights: false))
            },
            Step("insights-today") {
                self.model.hidePeek()
                self.model.draft.period = .today
                self.apply(Self.sample.map { ($0.id, $0.dollars * 0.09) })
                self.model.saveChanges()
                self.model.openInsights()
            },
            Step("insights") {
                self.model.draft.period = .month
                self.apply(Self.sample)
                self.model.saveChanges()
                self.model.openInsights()
            },
            Step("settings") { self.model.openSettings() },
            Step("costs") { self.model.settingsTab = .costs },
            Step("costs-details") { self.model.showUsageDetails = true },
            Step("costs-edit") { self.model.showUsageDetails = false; self.model.showEditRates = true },
        ]
        if ProcessInfo.processInfo.environment["TOKENUSAGE_SNAPSHOT_EDGE"] != nil {
            steps += edgeSteps()
        }
        if ProcessInfo.processInfo.environment["TOKENUSAGE_SNAPSHOT_FILM"] != nil {
            film()
        } else {
            next(steps, 0)
        }
    }

    private struct Step {
        let name: String
        let wait: Double
        let action: () -> Void
        init(_ name: String, wait: Double = 1.4, _ action: @escaping () -> Void) {
            self.name = name
            self.wait = wait
            self.action = action
        }
    }

    /// Sets the manual token counts so each model's cost in USD is the given amount.
    private func apply(_ spend: [(id: String, dollars: Double)]) {
        // A typical coding mix: mostly cache hits, some fresh input, cache writes and output.
        let mix = TokenBucket(input: 2_000_000, cacheWrite5m: 3_000_000, cacheWrite1h: 0, cacheRead: 100_000_000, output: 1_500_000)
        model.draft.manualTokens = [:]
        for (id, dollars) in spend {
            guard let m = model.draft.models.first(where: { $0.id == id }) else { continue }
            let k = dollars / mix.cost(m.rates)
            model.draft.manualTokens[id] = TokenBucket(input: (mix.input * k).rounded(), cacheWrite5m: (mix.cacheWrite5m * k).rounded(),
                                                       cacheWrite1h: 0, cacheRead: (mix.cacheRead * k).rounded(), output: (mix.output * k).rounded())
        }
    }

    /// Long names, big amounts, other currencies, and 0, 1 and 6 rows.
    private func edgeSteps() -> [Step] {
        let six: [(id: String, dollars: Double)] = [
            ("claude-opus-5-5", 12_345.67), ("gpt-6.3-astra", 987.65), ("claude-sonnet-5-5", 410.2),
            ("claude-fable-5-2", 99.5), ("claude-haiku-5-5", 8.35), ("codex-auto-review", 0.42),
        ]
        func setup(_ spend: [(id: String, dollars: Double)], currency: String = "USD", budgetOpus: Double = 100) {
            model.draft.currency = currency
            if let i = model.draft.models.firstIndex(where: { $0.id == "claude-opus-5-5" }) {
                model.draft.models[i].monthlyBudget = budgetOpus
                model.draft.models[i].name = "Claude Opus 5.5 Extended Preview"
            }
            apply(spend)
            model.saveChanges()
        }
        return [
            Step("edge-six") { setup(six, budgetOpus: 20_000); self.model.phase = .sidebar },
            Step("edge-six-hover") { self.model.hovered = self.model.rows.first?.id },
            Step("edge-six-hover-last") { self.model.hovered = self.model.rows.last?.id },
            Step("edge-inr") { self.model.hovered = nil; setup(six, currency: "INR", budgetOpus: 20_000) },
            Step("edge-inr-hover") { self.model.hovered = self.model.rows.first?.id },
            Step("edge-one") { self.model.hovered = nil; setup([six[1]], budgetOpus: 100) },
            Step("edge-one-hover") { self.model.hovered = self.model.rows.first?.id },
            Step("edge-empty") { self.model.hovered = nil; setup([]) },
            Step("edge-settings") { self.model.openSettings() },
            Step("edge-costs-six") { setup(six, budgetOpus: 20_000); self.model.openSettings(); self.model.settingsTab = .costs },
        ]
    }

    /// Plays a short tour and writes every frame as `<milliseconds>.png`, for the README animation.
    /// It runs at a tenth of the real speed, because drawing a frame to a file can take longer than showing it.
    private func film() {
        let slow = 10.0
        let m = model
        let rows = m.rows
        let tour: [(at: Double, action: () -> Void)] = [
            (0.9, { m.phase = .sidebar }),
            (2.1, { m.hovered = rows.dropFirst().first?.id }),
            (3.4, { m.hovered = rows.dropFirst(2).first?.id }),
            (4.7, { m.hovered = nil; m.headerHovered = true }),
            (5.5, { m.headerHovered = false; m.openInsights() }),
            (7.9, {
                m.draft.period = .week
                self.apply(Self.sample.map { ($0.id, $0.dollars * 0.26) })
                m.saveChanges()
            }),
            (10.1, { m.phase = .collapsed }),
            (11.0, {
                m.showPeek(Peek(title: "Sonnet 5.5 passed 80% of its budget", detail: "$81 of $100 in 30 days",
                                icon: "asterisk", colorIndex: 1, opensInsights: true))
            }),
            (13.4, { m.hidePeek() }),
        ]
        m.phase = .collapsed
        let start = Date()
        for t in tour {
            DispatchQueue.main.asyncAfter(deadline: .now() + t.at * slow) { withAnimation(AppModel.spring.speed(1 / slow)) { t.action() } }
        }
        let encode = DispatchQueue(label: "film", attributes: .concurrent)
        let done = DispatchGroup()
        Timer.scheduledTimer(withTimeInterval: slow / 40, repeats: true) { timer in
            MainActor.assumeIsolated {
                let ms = Int(Date().timeIntervalSince(start) * 1000 / slow)
                guard ms < 14_300 else {
                    timer.invalidate()
                    done.notify(queue: .main) { NSApp.terminate(nil) }
                    return
                }
                guard let image = self.render()?.cgImage else { return }
                let url = self.dir.appendingPathComponent(String(format: "%05d.png", ms))
                encode.async(group: done) {
                    try? NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:])?.write(to: url)
                }
            }
        }
    }

    private func next(_ steps: [Step], _ i: Int) {
        guard i < steps.count else {
            NSApp.terminate(nil)
            return
        }
        steps[i].action()
        DispatchQueue.main.asyncAfter(deadline: .now() + steps[i].wait) {
            self.capture(steps[i].name)
            self.next(steps, i + 1)
        }
    }

    private func capture(_ name: String) {
        try? render()?.representation(using: .png, properties: [:])?.write(to: dir.appendingPathComponent("\(name).png"))
    }

    private func render() -> NSBitmapImageRep? {
        let scale = 2
        guard let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(Layout.W) * scale, pixelsHigh: Int(Layout.H) * scale,
                                         bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                                         colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0) else { return nil }
        rep.size = host.bounds.size
        host.cacheDisplay(in: host.bounds, to: rep)
        return rep
    }
}
