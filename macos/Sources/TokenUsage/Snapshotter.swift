import AppKit
import SwiftUI

/// Debug aid: `TOKENUSAGE_SNAPSHOT=/some/dir TokenUsage` renders each UI state to PNG and quits.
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

    func run() {
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let root = ZStack {
            LinearGradient(colors: [Color(red: 0.05, green: 0.2, blue: 0.2), Color(red: 0.02, green: 0.06, blue: 0.08)],
                           startPoint: .topLeading, endPoint: .bottomTrailing)
            RootView().environmentObject(model)
        }
        host = NSHostingView(rootView: AnyView(root))
        host.frame = NSRect(x: 0, y: 0, width: Layout.W, height: Layout.H)
        window = NSWindow(contentRect: host.frame, styleMask: [.borderless], backing: .buffered, defer: false)
        window.contentView = host
        window.setFrameOrigin(NSPoint(x: -5000, y: -5000))
        window.orderFrontRegardless()

        model.start()
        waitForScan()
    }

    private func waitForScan() {
        if model.scanning || (model.settings.mode == .live && model.lastScan == nil) {
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { self.waitForScan() }
            return
        }
        if ProcessInfo.processInfo.environment["TOKENUSAGE_COSTS_ONLY"] != nil {
            let st = model.settings
            for (label, days) in [("today", 1), ("30d", 30)] {
                let start = Calendar.current.startOfDay(for: Date()).addingTimeInterval(-Double(days - 1) * 86400)
                let usage = model.usageByModel(st, since: start)
                let costs = usage.compactMap { id, u -> (String, Double)? in
                    guard let m = st.models.first(where: { $0.id == id }) else { return nil }
                    return (id, (m.cost(u) * 100).rounded() / 100)
                }.filter { $0.1 > 0 }.sorted { $0.1 > $1.1 }
                print(label, costs)
            }
            print("requests", model.requestCount)
            NSApp.terminate(nil)
            return
        }
        var steps: [(String, () -> Void)] = [
            ("1-collapsed", { self.model.phase = .collapsed }),
            ("2-sidebar", { self.model.phase = .sidebar }),
        ]
        for (i, row) in model.rows.prefix(2).enumerated() {
            steps.append(("3-hover-\(i)", { self.model.hovered = row.id }))
        }
        steps += [
            ("4-settings-sidebar", { self.model.hovered = nil; self.model.openSettings() }),
            ("5-settings-costs", { self.model.settingsTab = .costs }),
            ("6-costs-details", { self.model.showUsageDetails = true }),
            ("7-costs-edit", { self.model.showUsageDetails = false; self.model.showEditRates = true }),
            ("8-demo-settings", { self.model.draft.mode = .demo; self.model.showEditRates = false }),
            ("9-demo-sidebar", { self.model.saveChanges(); self.model.closeSettings(); self.model.phase = .sidebar }),
            ("10-demo-hover", { self.model.hovered = self.model.rows.last?.id }),
        ]
        next(steps, 0)
    }

    private func next(_ steps: [(String, () -> Void)], _ i: Int) {
        guard i < steps.count else {
            print("rows:", model.rows.map { "\($0.name) spent=\(String(format: "%.2f", $0.spent)) budget=\($0.budget) req=\($0.requests)" })
            NSApp.terminate(nil)
            return
        }
        steps[i].1()
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.9) {
            self.capture(steps[i].0)
            self.next(steps, i + 1)
        }
    }

    private func capture(_ name: String) {
        guard let rep = host.bitmapImageRepForCachingDisplay(in: host.bounds) else { return }
        host.cacheDisplay(in: host.bounds, to: rep)
        try? rep.representation(using: .png, properties: [:])?.write(to: dir.appendingPathComponent("\(name).png"))
    }
}
