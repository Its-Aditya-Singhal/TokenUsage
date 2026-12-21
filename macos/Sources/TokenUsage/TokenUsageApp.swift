import AppKit
import Combine
import SwiftUI

@main
enum TokenUsageMain {
    @MainActor static var delegate: AppDelegate?

    @MainActor static func main() {
        let app = NSApplication.shared
        let d = AppDelegate()
        delegate = d
        app.delegate = d
        app.setActivationPolicy(.accessory)
        app.run()
    }
}

final class NotchPanel: NSPanel {
    init(frame: NSRect) {
        super.init(contentRect: frame, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        isFloatingPanel = true
        level = .statusBar
        backgroundColor = .clear
        isOpaque = false
        hasShadow = false
        isMovable = false
        hidesOnDeactivate = false
        becomesKeyOnlyIfNeeded = true
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
    }

    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }
}

final class FirstMouseHostingView<Content: View>: NSHostingView<Content> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    let model = AppModel()
    private var panel: NotchPanel!
    private var monitors: [Any] = []
    private var recheckTimer: Timer?
    private var pendingEvaluate = false
    private var subscriptions = Set<AnyCancellable>()

    func applicationDidFinishLaunching(_ notification: Notification) {
        if let dir = ProcessInfo.processInfo.environment["TOKENUSAGE_SNAPSHOT"] {
            Snapshotter(model: model, dir: dir).run()
            return
        }
        panel = NotchPanel(frame: panelFrame())
        let host = FirstMouseHostingView(rootView: RootView().environmentObject(model))
        host.sizingOptions = []
        host.frame = NSRect(x: 0, y: 0, width: Layout.W, height: Layout.H)
        panel.contentView = host
        panel.ignoresMouseEvents = true
        panel.orderFrontRegardless()

        // Event-driven hover: nothing runs while the mouse is still, instead of polling 60 times a second.
        let mask: NSEvent.EventTypeMask = [.mouseMoved, .leftMouseDragged, .rightMouseDragged, .otherMouseDragged]
        if let g = NSEvent.addGlobalMonitorForEvents(matching: mask, handler: { [weak self] _ in
            MainActor.assumeIsolated { self?.evaluate() }
        }) { monitors.append(g) }
        if let l = NSEvent.addLocalMonitorForEvents(matching: mask, handler: { [weak self] e in
            MainActor.assumeIsolated { self?.evaluate() }
            return e
        }) { monitors.append(l) }
        // Clicks and data can change the layout under a still pointer.
        model.$phase.combineLatest(model.$rows.map(\.count).removeDuplicates())
            .sink { [weak self] _ in MainActor.assumeIsolated { self?.scheduleEvaluate() } }
            .store(in: &subscriptions)

        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification,
                                               object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.panel.setFrame(self.panelFrame(), display: true)
            }
        }

        model.start()
        evaluate()
    }

    private func panelFrame() -> NSRect {
        let screen = NSScreen.screens.first ?? NSScreen.main!
        let vf = screen.visibleFrame
        // Put the tab a little above the middle of the screen's right edge.
        var y = vf.midY + 60 + Layout.tabCY - Layout.H
        y = min(max(y, screen.frame.minY), vf.maxY - Layout.H)
        return NSRect(x: screen.frame.maxX - Layout.W, y: y, width: Layout.W, height: Layout.H)
    }

    private func scheduleEvaluate() {
        guard !pendingEvaluate else { return }
        pendingEvaluate = true
        DispatchQueue.main.async { [weak self] in
            MainActor.assumeIsolated {
                self?.pendingEvaluate = false
                self?.evaluate()
            }
        }
    }

    private func evaluate() {
        guard let panel else { return }
        let m = NSEvent.mouseLocation
        let f = panel.frame
        let local = CGPoint(x: m.x - f.minX, y: f.maxY - m.y)
        let result = model.handleMouse(local)
        if panel.ignoresMouseEvents == result.interactive {
            panel.ignoresMouseEvents = !result.interactive
        }
        recheckTimer?.invalidate()
        recheckTimer = nil
        if let delay = result.recheck {
            let t = Timer(timeInterval: delay, repeats: false) { [weak self] _ in
                MainActor.assumeIsolated { self?.evaluate() }
            }
            RunLoop.main.add(t, forMode: .common)
            recheckTimer = t
        }
    }
}
