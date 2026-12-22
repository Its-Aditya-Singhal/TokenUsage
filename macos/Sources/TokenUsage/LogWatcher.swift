import CoreServices
import Foundation

/// Reports changed log files without polling.
/// Folders that exist are watched with FSEvents. A folder that does not exist yet is waited for by watching
/// its nearest existing parent directory, which only reports changes to that directory's own entries.
final class LogWatcher: @unchecked Sendable {
    private let roots: [String]
    private let latency: TimeInterval
    private let onChange: @Sendable (Set<String>?) -> Void
    private let queue = DispatchQueue(label: "TokenUsage.LogWatcher", qos: .utility)

    // All of this is touched on `queue` only.
    private var running = false
    private var stream: FSEventStreamRef?
    private var streamPaths: [String] = []
    private var parentWatches: [DispatchSourceFileSystemObject] = []
    private var pending = Set<String>()
    private var pendingFull = false
    private var hasPending = false
    private var lastFire: Date?
    private var timer: DispatchSourceTimer?

    /// `onChange` gets the changed .jsonl paths, or nil when a full scan is needed. Called on a background queue.
    /// It fires at once for the first change after a quiet spell, then at most once per `latency` while changes keep coming.
    init(roots: [String], latency: TimeInterval, onChange: @escaping @Sendable (Set<String>?) -> Void) {
        self.roots = roots.map { URL(fileURLWithPath: $0).resolvingSymlinksInPath().path }
        self.latency = latency
        self.onChange = onChange
    }

    deinit { teardown() }

    func start() {
        queue.sync {
            guard !running else { return }
            running = true
            reconcile()
        }
    }

    func stop() {
        queue.sync {
            running = false
            teardown()
            pending.removeAll()
            pendingFull = false
            hasPending = false
        }
    }

    // MARK: watching

    private func teardown() {
        if let s = stream {
            FSEventStreamStop(s)
            FSEventStreamInvalidate(s)
            FSEventStreamRelease(s)
            stream = nil
            streamPaths = []
        }
        for w in parentWatches { w.cancel() }
        parentWatches = []
        timer?.cancel()
        timer = nil
    }

    private func isDirectory(_ path: String) -> Bool {
        var d: ObjCBool = false
        return FileManager.default.fileExists(atPath: path, isDirectory: &d) && d.boolValue
    }

    /// Brings the watches in line with which roots exist right now.
    private func reconcile() {
        guard running else { return }
        let existing = roots.filter(isDirectory)
        if existing != streamPaths || (stream == nil && !existing.isEmpty) {
            if let s = stream {
                FSEventStreamStop(s)
                FSEventStreamInvalidate(s)
                FSEventStreamRelease(s)
                stream = nil
            }
            streamPaths = existing
            if !existing.isEmpty { stream = makeStream(existing) }
        }

        for w in parentWatches { w.cancel() }
        parentWatches = []
        var parents = Set<String>()
        for root in roots where !isDirectory(root) {
            var p = (root as NSString).deletingLastPathComponent
            while p.count > 1, !isDirectory(p) { p = (p as NSString).deletingLastPathComponent }
            parents.insert(p)
        }
        for p in parents.sorted() {
            let fd = open(p, O_EVTONLY)
            guard fd >= 0 else { continue }
            let src = DispatchSource.makeFileSystemObjectSource(fileDescriptor: fd, eventMask: [.write, .rename, .delete, .link], queue: queue)
            src.setEventHandler { [weak self] in
                guard let self, self.running else { return }
                let before = self.streamPaths
                self.reconcile()
                // A watched folder appeared: whatever it holds is new.
                if self.streamPaths != before { self.note(nil) }
            }
            src.setCancelHandler { close(fd) }
            src.resume()
            parentWatches.append(src)
        }
        // A folder created between the check and the watch would otherwise go unnoticed.
        if !parents.isEmpty, roots.filter(isDirectory) != streamPaths { reconcile() }
    }

    private func makeStream(_ paths: [String]) -> FSEventStreamRef? {
        var ctx = FSEventStreamContext(version: 0, info: Unmanaged.passUnretained(self).toOpaque(),
                                       retain: nil, release: nil, copyDescription: nil)
        let callback: FSEventStreamCallback = { _, info, count, eventPaths, eventFlags, _ in
            guard let info else { return }
            let me = Unmanaged<LogWatcher>.fromOpaque(info).takeUnretainedValue()
            let list = unsafeBitCast(eventPaths, to: CFArray.self) as? [String] ?? []
            me.handle(paths: list, flags: Array(UnsafeBufferPointer(start: eventFlags, count: count)))
        }
        let flags = FSEventStreamCreateFlags(kFSEventStreamCreateFlagFileEvents | kFSEventStreamCreateFlagUseCFTypes
                                             | kFSEventStreamCreateFlagWatchRoot | kFSEventStreamCreateFlagNoDefer)
        guard let s = FSEventStreamCreate(nil, callback, &ctx, paths as CFArray, FSEventStreamEventId(kFSEventStreamEventIdSinceNow),
                                          0.1, flags) else { return nil }
        FSEventStreamSetDispatchQueue(s, queue)
        FSEventStreamStart(s)
        return s
    }

    // MARK: events

    private func handle(paths: [String], flags: [FSEventStreamEventFlags]) {
        guard running else { return }
        let scanAll = FSEventStreamEventFlags(kFSEventStreamEventFlagMustScanSubDirs | kFSEventStreamEventFlagUserDropped
                                              | kFSEventStreamEventFlagKernelDropped | kFSEventStreamEventFlagRootChanged
                                              | kFSEventStreamEventFlagMount | kFSEventStreamEventFlagUnmount)
        let dirMoved = FSEventStreamEventFlags(kFSEventStreamEventFlagItemRenamed | kFSEventStreamEventFlagItemRemoved)
        var changed = Set<String>()
        var full = false
        var rootsMoved = false
        for (i, path) in paths.enumerated() {
            let f = i < flags.count ? flags[i] : 0
            if f & FSEventStreamEventFlags(kFSEventStreamEventFlagRootChanged) != 0 { rootsMoved = true }
            if f & scanAll != 0 { full = true; continue }
            if f & FSEventStreamEventFlags(kFSEventStreamEventFlagItemIsDir) != 0 {
                // A folder moved in or out carries files that get no events of their own.
                if f & dirMoved != 0 { full = true }
                continue
            }
            if path.hasSuffix(".jsonl") { changed.insert(path) }
        }
        if rootsMoved { reconcile() }
        if full { note(nil) } else if !changed.isEmpty { note(changed) }
    }

    /// nil asks for a full scan.
    private func note(_ paths: Set<String>?) {
        if let paths {
            if !pendingFull { pending.formUnion(paths) }
        } else {
            pendingFull = true
            pending.removeAll()
        }
        hasPending = true
        schedule()
    }

    private func schedule() {
        guard hasPending, timer == nil else { return }
        let wait = lastFire.map { max(0, latency - Date().timeIntervalSince($0)) } ?? 0
        if wait <= 0.001 {
            flush()
            return
        }
        let t = DispatchSource.makeTimerSource(queue: queue)
        t.schedule(deadline: .now() + wait, leeway: .milliseconds(Int(latency * 100)))
        t.setEventHandler { [weak self] in
            guard let self else { return }
            self.timer?.cancel()
            self.timer = nil
            self.flush()
        }
        timer = t
        t.resume()
    }

    private func flush() {
        guard hasPending, running else { return }
        let out: Set<String>? = pendingFull ? nil : pending
        pending.removeAll()
        pendingFull = false
        hasPending = false
        lastFire = Date()
        onChange(out)
    }
}
