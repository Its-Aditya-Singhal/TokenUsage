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

        // A typical coding mix: mostly cache hits, some fresh input, cache writes and output.
        let mix = TokenBucket(input: 2_000_000, cacheWrite5m: 3_000_000, cacheWrite1h: 0, cacheRead: 100_000_000, output: 1_500_000)
        model.draft.mode = .manual
        model.draft.period = .month
        for (id, dollars) in Self.sample {
            guard let m = model.draft.models.first(where: { $0.id == id }) else { continue }
            let k = dollars / mix.cost(m.rates)
            model.draft.manualTokens[id] = TokenBucket(input: (mix.input * k).rounded(), cacheWrite5m: (mix.cacheWrite5m * k).rounded(),
                                                       cacheWrite1h: 0, cacheRead: (mix.cacheRead * k).rounded(), output: (mix.output * k).rounded())
        }
        model.saveChanges()

        let rows = model.rows
        func display(_ d: RingDisplay) -> () -> Void {
            { self.model.draft.ringDisplay = d; self.model.saveChanges() }
        }
        let steps: [(String, () -> Void)] = [
            ("collapsed", { self.model.phase = .collapsed }),
            ("sidebar", { self.model.phase = .sidebar }),
            ("hover", { self.model.hovered = rows.dropFirst().first?.id }),
            ("hover-over-budget", { self.model.hovered = rows.first?.id }),
            ("pinned", { self.model.hovered = nil; self.model.pinned = rows.dropFirst(2).first?.id }),
            ("money", { self.model.pinned = nil; display(.moneyAndPercent)() }),
            ("tokens", display(.tokens)),
            ("settings", { display(.percent)(); self.model.openSettings() }),
            ("costs", { self.model.settingsTab = .costs }),
            ("costs-details", { self.model.showUsageDetails = true }),
            ("costs-edit", { self.model.showUsageDetails = false; self.model.showEditRates = true }),
        ]
        next(steps, 0)
    }

    private func next(_ steps: [(String, () -> Void)], _ i: Int) {
        guard i < steps.count else {
            NSApp.terminate(nil)
            return
        }
        steps[i].1()
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.0) {
            self.capture(steps[i].0)
            self.next(steps, i + 1)
        }
    }

    private func capture(_ name: String) {
        let scale = 2
        guard let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(Layout.W) * scale, pixelsHigh: Int(Layout.H) * scale,
                                         bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                                         colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0) else { return }
        rep.size = host.bounds.size
        host.cacheDisplay(in: host.bounds, to: rep)
        try? rep.representation(using: .png, properties: [:])?.write(to: dir.appendingPathComponent("\(name).png"))
    }
}
