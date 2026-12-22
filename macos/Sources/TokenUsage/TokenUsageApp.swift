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
    /// Esc, while the panel is key.
    var onEscape: (() -> Void)?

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

    override func cancelOperation(_ sender: Any?) { onEscape?() }

    override func keyDown(with event: NSEvent) {
        if event.keyCode == 53 { onEscape?() } else { super.keyDown(with: event) }
    }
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
    private let hotKey = HotKey()
    private var displayID: CGDirectDisplayID?

    func applicationDidFinishLaunching(_ notification: Notification) {
        if let dir = ProcessInfo.processInfo.environment["TOKENUSAGE_SNAPSHOT"] {
            Snapshotter(model: model, dir: dir).run()
            return
        }
        panel = NotchPanel(frame: panelFrame(for: screenForSettings()))
        panel.onEscape = { [weak self] in self?.model.escape() }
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
        // Clicks in other apps close Insights and the held-open sidebar. Mouse events need no permission.
        if let g = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown, .otherMouseDown], handler: { [weak self] _ in
            MainActor.assumeIsolated { self?.model.outsideClick() }
        }) { monitors.append(g) }

        // Clicks and data can change the layout under a still pointer.
        model.$phase.combineLatest(model.$rows.map(\.count).removeDuplicates(), model.$peek.map { $0 != nil }.removeDuplicates())
            .sink { [weak self] _ in MainActor.assumeIsolated { self?.scheduleEvaluate() } }
            .store(in: &subscriptions)

        // Esc needs key status. Take it only while something the user opened asks for it, and give it back after.
        model.$phase.combineLatest(model.$held).map { _, _ in () }
            .receive(on: DispatchQueue.main)
            .sink { [weak self] in MainActor.assumeIsolated { self?.syncKeyStatus() } }
            .store(in: &subscriptions)

        model.$settings.map(\.hotkey).removeDuplicates().receive(on: DispatchQueue.main)
            .sink { [weak self] _ in MainActor.assumeIsolated { self?.applyHotKey() } }
            .store(in: &subscriptions)
        model.$settings.map(\.screen).removeDuplicates().dropFirst().receive(on: DispatchQueue.main)
            .sink { [weak self] _ in MainActor.assumeIsolated { guard let self, !NSScreen.screens.isEmpty else { return }; self.moveToScreen(self.screenForSettings(), force: true) } }
            .store(in: &subscriptions)

        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification,
                                               object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated {
                // No screens at all while displays reconfigure or sleep: wait for the next notification.
                guard let self, !NSScreen.screens.isEmpty else { return }
                // The screen we were on may be gone, or the menu-bar screen may have changed.
                let current = self.displayID.flatMap { id in NSScreen.screens.first { Self.id(of: $0) == id } }
                let target = self.model.settings.screen == .main ? self.screenForSettings() : (current ?? self.screenForSettings())
                self.moveToScreen(target, force: true)
            }
        }

        model.start()
        evaluate()
    }

    // MARK: key status

    private func syncKeyStatus() {
        guard let panel else { return }
        if model.wantsKey {
            if !panel.isKeyWindow { panel.makeKey() }
        } else if panel.isKeyWindow {
            // Hand key status back to the app the user was in.
            panel.orderOut(nil)
            panel.orderFrontRegardless()
        }
    }

    // MARK: shortcut

    private func applyHotKey() {
        if model.settings.hotkey {
            model.hotkeyConflict = !hotKey.register { [weak self] in self?.model.shortcutPressed() }
        } else {
            hotKey.unregister()
            model.hotkeyConflict = false
        }
    }

    // MARK: screens

    private static func id(of screen: NSScreen) -> CGDirectDisplayID? {
        (screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber)?.uint32Value
    }

    /// The menu-bar screen, or the one under the pointer.
    private func screenForSettings() -> NSScreen {
        let main = NSScreen.screens.first ?? NSScreen.main!
        guard model.settings.screen == .pointer else { return main }
        return screen(at: NSEvent.mouseLocation) ?? displayID.flatMap { id in NSScreen.screens.first { Self.id(of: $0) == id } } ?? main
    }

    private func screen(at p: NSPoint) -> NSScreen? {
        NSScreen.screens.first { $0.frame.insetBy(dx: -1, dy: -1).contains(p) }
    }

    private func panelFrame(for screen: NSScreen) -> NSRect {
        displayID = Self.id(of: screen)
        let vf = screen.visibleFrame
        // Put the tab a little above the middle of the screen's right edge.
        var y = vf.midY + 60 + Layout.tabCY - Layout.H
        y = min(max(y, screen.frame.minY), vf.maxY - Layout.H)
        return NSRect(x: screen.frame.maxX - Layout.W, y: y, width: Layout.W, height: Layout.H)
    }

    private func moveToScreen(_ screen: NSScreen, force: Bool = false) {
        guard let panel else { return }
        if !force, Self.id(of: screen) == displayID { return }
        panel.setFrame(panelFrame(for: screen), display: true)
    }

    // MARK: pointer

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
        // Follow pointer: hop to the pointer's screen, only while nothing is open and only on events that already arrive.
        if model.settings.screen == .pointer, model.phase == .collapsed, model.peek == nil,
           let s = screen(at: m), Self.id(of: s) != displayID {
            moveToScreen(s)
        }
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
