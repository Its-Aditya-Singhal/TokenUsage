import AppKit
import Carbon.HIToolbox

/// Global shortcut ⌃⌥⌘T through Carbon, which needs no permission.
@MainActor
final class HotKey {
    private var ref: EventHotKeyRef?
    private static var handlerInstalled = false
    private static var action: (@MainActor () -> Void)?

    var isRegistered: Bool { ref != nil }

    /// Returns false when another app already owns the shortcut.
    @discardableResult
    func register(_ action: @escaping @MainActor () -> Void) -> Bool {
        unregister()
        HotKey.action = action
        if !HotKey.handlerInstalled {
            var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
            let status = InstallEventHandler(GetApplicationEventTarget(), { _, _, _ in
                DispatchQueue.main.async { MainActor.assumeIsolated { HotKey.action?() } }
                return noErr
            }, 1, &spec, nil, nil)
            guard status == noErr else { return false }
            HotKey.handlerInstalled = true
        }
        let id = EventHotKeyID(signature: OSType(0x544B5545), id: 1)  // 'TKUE'
        var out: EventHotKeyRef?
        let status = RegisterEventHotKey(UInt32(kVK_ANSI_T), UInt32(controlKey | optionKey | cmdKey), id,
                                         GetApplicationEventTarget(), 0, &out)
        guard status == noErr, let out else { return false }
        ref = out
        return true
    }

    func unregister() {
        if let ref { UnregisterEventHotKey(ref) }
        ref = nil
    }
}
