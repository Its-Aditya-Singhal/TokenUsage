import Foundation

struct UsageRecord: Sendable {
    /// Hash of the response id, so one response logged several times counts once.
    let key: UInt64
    let date: Date
    let model: String
    let tokens: TokenBucket
    /// Project path from the log's working directory; "" when unknown.
    var project: String = ""

    init(key: UInt64, date: Date, model: String, tokens: TokenBucket, project: String = "") {
        self.key = key
        self.date = date
        self.model = model
        self.tokens = tokens
        self.project = project
    }

    init(key: String, date: Date, model: String, tokens: TokenBucket, project: String = "") {
        self.init(key: Fnv.hash(key), date: date, model: model, tokens: tokens, project: project)
    }
}

/// 64-bit FNV-1a, fed piece by piece so no joined string is built.
enum Fnv {
    static let start: UInt64 = 0xcbf29ce484222325
    static func feed(_ h: UInt64, _ s: String) -> UInt64 {
        var h = h
        for b in s.utf8 { h = (h ^ UInt64(b)) &* 0x100000001b3 }
        return h
    }
    static func feed(_ h: UInt64, _ p: UnsafePointer<UInt8>, _ n: Int) -> UInt64 {
        var h = h
        for i in 0..<n { h = (h ^ UInt64(p[i])) &* 0x100000001b3 }
        return h
    }
    static func hash(_ s: String) -> UInt64 { feed(start, s) }
}

struct ScanResult: Sendable {
    let records: [UsageRecord]
    let files: Int
    let duration: TimeInterval
    /// false when no log changed since the previous scan; `records` is then the previous result.
    let changed: Bool
    /// true for early deliveries of a first scan that is still running: some files are missing.
    /// Show them, but do not raise budget alerts from them. The final result always has `partial == false`.
    var partial = false
}

/// Reads token usage from local Claude Code and Codex logs.
/// Logs are append-only, so a file that grew is parsed only from where the last scan stopped,
/// and its new records are applied to the merged set without touching the rest.
final class LogScanner: @unchecked Sendable {
    struct Roots: Sendable {
        var claude: [String]
        var codex: [String]
    }

    fileprivate struct CachedFile {
        var kind: Kind
        var inode: UInt64
        var mtime: Date
        var size: Int
        /// Bytes consumed so far: everything up to and including the last complete line.
        var offset: Int
        var records: [UsageRecord]
        /// Codex: the model named by the latest `turn_context`, carried into appended lines.
        var codexModel: String?
        /// First working directory seen in the file.
        var project: String?

        init(kind: Kind, inode: UInt64) {
            self.kind = kind
            self.inode = inode
            mtime = .distantPast
            size = 0
            offset = 0
            records = []
        }
    }

    private let queue = DispatchQueue(label: "TokenUsage.LogScanner", qos: .utility)
    private var cache: [String: CachedFile] = [:]
    /// Merged, de-duplicated records, and where each key sits in `all`.
    private var all: [UsageRecord] = []
    private var index: [UInt64: Int] = [:]
    private var oldest = Date.distantFuture
    private var hasScanned = false
    private let window: TimeInterval = 31 * 86_400
    /// Records are only dropped once they are this much past the window, so a rebuild is rare.
    private let slack: TimeInterval = 86_400
    private let rootsOverride: Roots?

    /// `roots` replaces the usual folders (tests).
    init(roots: Roots? = nil) { rootsOverride = roots }

    /// Folders that hold logs, whether or not they exist yet.
    static var roots: [String] {
        let r = defaultRoots()
        return r.claude + r.codex
    }

    static func defaultRoots(env: [String: String] = ProcessInfo.processInfo.environment,
                             home: String = FileManager.default.homeDirectoryForCurrentUser.path) -> Roots {
        var claude = [home + "/.claude/projects", home + "/.config/claude/projects"]
        if let dirs = env["CLAUDE_CONFIG_DIR"] {
            for d in dirs.split(separator: ",") where !d.isEmpty { claude.append(String(d) + "/projects") }
        }
        let codexHome = env["CODEX_HOME"] ?? home + "/.codex"
        var seen = Set<String>()
        func unique(_ l: [String]) -> [String] { l.filter { seen.insert($0).inserted } }
        return Roots(claude: unique(claude), codex: unique([codexHome + "/sessions", codexHome + "/archived_sessions"]))
    }

    /// `paths` limits the scan to those files; nil looks at everything.
    /// While a first scan runs, `partial` (if given) is called on this scanner's queue, like `completion`,
    /// with what has been read so far, newest files first. Those results have `partial == true`.
    func scan(paths: Set<String>? = nil, partial: (@Sendable (ScanResult) -> Void)? = nil,
              completion: @escaping @Sendable (ScanResult) -> Void) {
        queue.async { [self] in
            let started = Date()
            let cutoff = started.addingTimeInterval(-window)
            var changed = !hasScanned
            var rebuild = false
            var jobs: [Job] = []

            func plan(_ path: String, _ f: StatInfo, _ kind: Kind) {
                if let c = cache[path] {
                    if c.inode == f.inode, f.size >= c.offset {
                        guard c.mtime != f.mtime || c.size != f.size else { return }
                        jobs.append(Job(path: path, kind: kind, info: f, state: c, fresh: false))
                    } else {
                        jobs.append(Job(path: path, kind: kind, info: f, state: CachedFile(kind: kind, inode: f.inode), fresh: true))
                    }
                } else {
                    jobs.append(Job(path: path, kind: kind, info: f, state: CachedFile(kind: kind, inode: f.inode), fresh: true))
                }
            }
            func drop(_ path: String) {
                if cache.removeValue(forKey: path) != nil {
                    rebuild = true
                    changed = true
                }
            }

            if let paths, hasScanned {
                let roots = resolvedRoots()
                for p in paths where p.hasSuffix(".jsonl") {
                    let path = LogScanner.canonical(p)
                    guard let kind = roots.kind(of: path) else { continue }
                    if let f = statFile(path), f.mtime >= cutoff { plan(path, f, kind) } else { drop(path) }
                }
            } else {
                var seen = Set<String>()
                for f in logFiles(modifiedAfter: cutoff) {
                    seen.insert(f.path)
                    plan(f.path, f.info, f.kind)
                }
                for path in cache.keys where !seen.contains(path) { drop(path) }
            }

            // Newest first, so recent usage is in before old.
            jobs.sort { $0.info.mtime > $1.info.mtime }
            let early = !hasScanned && partial != nil
            let milestones = early ? [started.addingTimeInterval(-36 * 3600), started.addingTimeInterval(-8 * 86_400)] : []
            var needed = milestones.map { m in max(1, jobs.filter { $0.info.mtime >= m }.count) }
            var finished = [Bool](repeating: false, count: jobs.count)
            var prefix = 0

            run(jobs) { idx, result in
                let job = jobs[idx]
                if job.fresh {
                    if cache[job.path] != nil { rebuild = true }
                    cache[job.path] = result
                    if !rebuild { apply(result.records, cutoff: cutoff) }
                } else {
                    cache[job.path] = result
                    if !rebuild { apply(result.records[job.state.records.count...], cutoff: cutoff) }
                }
                changed = true
                guard early, !rebuild, let partial else { return }
                finished[idx] = true
                while prefix < jobs.count, finished[prefix] { prefix += 1 }
                if let first = needed.first, prefix >= first, prefix < jobs.count {
                    needed.removeAll { $0 <= prefix }
                    partial(ScanResult(records: all, files: cache.count, duration: Date().timeIntervalSince(started),
                                       changed: true, partial: true))
                }
            }

            if rebuild || oldest < started.addingTimeInterval(-window - slack) { rebuildMerged(cutoff: cutoff) }
            hasScanned = true
            completion(ScanResult(records: all, files: cache.count,
                                  duration: Date().timeIntervalSince(started), changed: changed))
        }
    }

    private struct Job {
        let path: String
        let kind: Kind
        let info: StatInfo
        /// Where parsing resumes: empty for a new or replaced file.
        let state: CachedFile
        let fresh: Bool
    }

    private static let workerCount = 3

    /// Parses the jobs, a few files at a time when there is a lot to read, and hands each result back on this queue.
    private func run(_ jobs: [Job], _ done: (Int, CachedFile) -> Void) {
        guard !jobs.isEmpty else { return }
        let bytes = jobs.reduce(0) { $0 + max(0, $1.info.size - $1.state.offset) }
        if jobs.count < 2 || bytes < 8 << 20 {
            let w = worker(0)
            for (i, j) in jobs.enumerated() { done(i, autoreleasepool { w.parse(j.path, j.info, j.state) }) }
            return
        }
        let box = Mailbox()
        let n = min(Self.workerCount, jobs.count)
        for k in 0..<n {
            let w = worker(k)
            DispatchQueue.global(qos: .utility).async {
                while let i = box.nextJob(limit: jobs.count) {
                    let j = jobs[i]
                    box.put(i, autoreleasepool { w.parse(j.path, j.info, j.state) })
                }
            }
        }
        for _ in 0..<jobs.count {
            let (i, r) = box.take()
            done(i, r)
        }
    }

    private var workers: [Worker] = []
    private func worker(_ k: Int) -> Worker {
        while workers.count <= k { workers.append(Worker()) }
        return workers[k]
    }

    private final class Mailbox: @unchecked Sendable {
        private let lock = NSLock()
        private let sem = DispatchSemaphore(value: 0)
        private var next = 0
        private var ready: [(Int, CachedFile)] = []
        func nextJob(limit: Int) -> Int? {
            lock.lock(); defer { lock.unlock() }
            guard next < limit else { return nil }
            next += 1
            return next - 1
        }
        func put(_ i: Int, _ r: CachedFile) {
            lock.lock(); ready.append((i, r)); lock.unlock()
            sem.signal()
        }
        func take() -> (Int, CachedFile) {
            sem.wait()
            lock.lock(); defer { lock.unlock() }
            return ready.removeFirst()
        }
    }

    /// Adds records to the merged set. The same response is often logged more than once; the most complete copy wins.
    private func apply<S: Sequence>(_ records: S, cutoff: Date) where S.Element == UsageRecord {
        for r in records where r.date >= cutoff {
            if let i = index[r.key] {
                if LogScanner.better(r, than: all[i]) { all[i] = r }
            } else {
                index[r.key] = all.count
                all.append(r)
                if r.date < oldest { oldest = r.date }
            }
        }
    }

    /// The most complete copy wins; equal copies are told apart by content so the outcome does not depend on file order.
    static func better(_ a: UsageRecord, than b: UsageRecord) -> Bool {
        if a.tokens.total != b.tokens.total { return a.tokens.total > b.tokens.total }
        if a.date != b.date { return a.date < b.date }
        if a.project != b.project { return a.project < b.project }
        return a.model < b.model
    }

    /// Merges every file again, dropping records past the window. Used when a file shrank, was replaced or vanished.
    private func rebuildMerged(cutoff: Date) {
        all.removeAll(keepingCapacity: true)
        index.removeAll(keepingCapacity: true)
        oldest = .distantFuture
        for path in cache.keys.sorted() {
            guard var c = cache[path] else { continue }
            if c.records.contains(where: { $0.date < cutoff }) {
                c.records.removeAll { $0.date < cutoff }
                cache[path] = c
            }
            apply(c.records, cutoff: cutoff)
        }
    }

    /// Where a Claude or Codex working directory names a worktree, the project is the repository around it.
    static func projectPath(_ cwd: String) -> String {
        if let r = cwd.range(of: "/.claude/worktrees/") { return String(cwd[..<r.lowerBound]) }
        if cwd.hasSuffix("/.claude/worktrees") { return String(cwd.dropLast("/.claude/worktrees".count)) }
        return cwd
    }

    // MARK: files

    fileprivate enum Kind { case claude, codex }

    fileprivate struct StatInfo {
        let mtime: Date
        let size: Int
        let inode: UInt64
    }

    private struct LogFile {
        let path: String
        let kind: Kind
        let info: StatInfo
    }

    private struct ResolvedRoots {
        var claude: [String]
        var codex: [String]
        func kind(of path: String) -> Kind? {
            if claude.contains(where: { path.hasPrefix($0 + "/") }) { return .claude }
            if codex.contains(where: { path.hasPrefix($0 + "/") }) { return .codex }
            return nil
        }
    }

    /// Same spelling for a path however it was reached (/var vs /private/var, symlinked folders), even if the file is gone.
    static func canonical(_ path: String) -> String {
        let u = URL(fileURLWithPath: path)
        return u.deletingLastPathComponent().resolvingSymlinksInPath().appendingPathComponent(u.lastPathComponent).path
    }

    private func resolvedRoots() -> ResolvedRoots {
        let r = rootsOverride ?? LogScanner.defaultRoots()
        func resolve(_ l: [String]) -> [String] {
            var seen = Set<String>()
            return l.map { URL(fileURLWithPath: $0).resolvingSymlinksInPath().path }.filter { seen.insert($0).inserted }
        }
        return ResolvedRoots(claude: resolve(r.claude), codex: resolve(r.codex))
    }

    private func statFile(_ path: String) -> StatInfo? {
        var st = stat()
        guard stat(path, &st) == 0, (st.st_mode & S_IFMT) == S_IFREG else { return nil }
        let t = st.st_mtimespec
        return StatInfo(mtime: Date(timeIntervalSince1970: TimeInterval(t.tv_sec) + TimeInterval(t.tv_nsec) / 1e9),
                        size: Int(st.st_size), inode: UInt64(st.st_ino))
    }

    private func logFiles(modifiedAfter cutoff: Date) -> [LogFile] {
        let fm = FileManager.default
        let roots = resolvedRoots()
        var out: [LogFile] = []
        var seen = Set<String>()
        var dirs: [String: String] = [:]
        func collect(_ roots: [String], _ kind: Kind) {
            for root in roots {
                guard let e = fm.enumerator(at: URL(fileURLWithPath: root), includingPropertiesForKeys: nil,
                                            options: [.skipsHiddenFiles]) else { continue }
                for case let url as URL in e where url.pathExtension == "jsonl" {
                    let dir = url.deletingLastPathComponent().path
                    let resolved: String
                    if let hit = dirs[dir] {
                        resolved = hit
                    } else {
                        resolved = URL(fileURLWithPath: dir).resolvingSymlinksInPath().path
                        dirs[dir] = resolved
                    }
                    let path = resolved + "/" + url.lastPathComponent
                    guard let info = statFile(path), info.mtime >= cutoff, seen.insert(path).inserted else { continue }
                    out.append(LogFile(path: path, kind: kind, info: info))
                }
            }
        }
        collect(roots.claude, .claude)
        collect(roots.codex, .codex)
        return out
    }
}

extension LogScanner {
    /// "2025-01-02T03:04:05.678Z" without a formatter. nil for any other shape.
    static func fastDate(_ s: String) -> Date? {
        var s = s
        return s.withUTF8 { b -> Date? in
            guard b.count >= 20, b[b.count - 1] == 0x5A, b[4] == 0x2D, b[7] == 0x2D, b[10] == 0x54,
                  b[13] == 0x3A, b[16] == 0x3A else { return nil }
            func num(_ from: Int, _ n: Int) -> Int? {
                var v = 0
                for i in from..<from + n {
                    let d = Int(b[i]) - 48
                    guard d >= 0, d <= 9 else { return nil }
                    v = v * 10 + d
                }
                return v
            }
            guard let y = num(0, 4), let mo = num(5, 2), let d = num(8, 2), let h = num(11, 2),
                  let mi = num(14, 2), let sec = num(17, 2), mo >= 1, mo <= 12, d >= 1, d <= 31 else { return nil }
            var frac = 0.0
            if b.count > 20 {
                guard b[19] == 0x2E else { return nil }
                var scale = 0.1
                for i in 20..<b.count - 1 {
                    let digit = Int(b[i]) - 48
                    guard digit >= 0, digit <= 9 else { return nil }
                    frac += Double(digit) * scale
                    scale /= 10
                }
            } else if b[19] != 0x5A {
                return nil
            }
            // Days from civil (proleptic Gregorian), epoch 1970-01-01.
            let yy = mo <= 2 ? y - 1 : y
            let era = (yy >= 0 ? yy : yy - 399) / 400
            let yoe = yy - era * 400
            let doy = (153 * (mo + (mo > 2 ? -3 : 9)) + 2) / 5 + d - 1
            let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy
            let days = era * 146_097 + doe - 719_468
            return Date(timeIntervalSince1970: Double(days * 86_400 + h * 3600 + mi * 60 + sec) + frac)
        }
    }
}

/// Parses one log file from a saved position. Holds no scanner state, so several can run at once.
fileprivate final class Worker {
    private var interned: [String: String] = [:]
    private lazy var isoFrac: ISO8601DateFormatter = {
        let f = ISO8601DateFormatter()
        f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return f
    }()
    private lazy var iso = ISO8601DateFormatter()

    private static let claudeFilter = LineFilter(anchor: "usa", needles: [("\"usage\"", 1)])
    private static let codexFilter = LineFilter(anchor: "n_", needles: [
        ("token_usage_record", 4), ("\"turn_context\"", 4), ("\"session_meta\"", 7)])

    /// For a Codex line longer than the buffer: does its `type`, which comes before the payload, say we read it?
    /// Unsure counts as yes.
    static func codexNeedsLine(_ p: UnsafePointer<UInt8>, _ n: Int) -> Bool {
        var r = JSONReader(p, n)
        guard r.take(0x7B) else { return true }
        while true {
            r.skipSpace()
            guard let key = r.string(), r.take(0x3A) else { return true }
            if r.equals(key, "type") {
                guard let t = r.text() else { return true }
                return t == "token_usage_record" || t == "turn_context" || t == "session_meta"
            }
            if r.equals(key, "payload") { return true }
            guard r.skipValue() else { return true }
            guard r.take(0x2C) else { return true }
        }
    }

    private func intern(_ s: String) -> String {
        if let hit = interned[s] { return hit }
        interned[s] = s
        return s
    }

    private func date(_ s: String?) -> Date? {
        guard let s else { return nil }
        return LogScanner.fastDate(s) ?? isoFrac.date(from: s) ?? iso.date(from: s)
    }

    func parse(_ path: String, _ f: LogScanner.StatInfo, _ state: LogScanner.CachedFile) -> LogScanner.CachedFile {
        var c = state
        let fd = open(path, O_RDONLY)
        guard fd >= 0 else { return c }
        defer { close(fd) }
        guard lseek(fd, off_t(c.offset), SEEK_SET) >= 0 else { return c }

        var cap = 4 << 20
        var buf = UnsafeMutablePointer<UInt8>.allocate(capacity: cap)
        defer { buf.deallocate() }
        var filled = 0
        var base = c.offset
        var eof = false
        let claude = c.kind == .claude
        var project = c.project
        var codexModel = c.codexModel

        /// true when the line was complete JSON (or skipped as irrelevant), false when it is cut short.
        func visit(_ p: UnsafePointer<UInt8>, _ n: Int) -> Bool? {
            if claude {
                guard Worker.claudeFilter.matches(p, n) else { return nil }
                return autoreleasepool { claudeLine(p, n, &project, &c) }
            }
            guard Worker.codexFilter.matches(p, n) else { return nil }
            return autoreleasepool { codexLine(p, n, &project, &codexModel, &c) }
        }

        let filter = claude ? Worker.claudeFilter : Worker.codexFilter
        let overlap = 32
        // Lines longer than the buffer (embedded images) are looked through in pieces and dropped when
        // they hold nothing we read, so memory stays flat. A line that does match is read again whole.
        var discarding = false
        var keepWhole = false
        var lineAt = 0

        while !eof {
            if filled == cap {
                if keepWhole {
                    let bigger = UnsafeMutablePointer<UInt8>.allocate(capacity: cap * 2)
                    bigger.update(from: buf, count: filled)
                    buf.deallocate()
                    buf = bigger
                    cap *= 2
                } else if claude ? filter.matches(buf, filled) : Worker.codexNeedsLine(buf, filled) {
                    keepWhole = true
                    continue
                } else {
                    discarding = true
                    lineAt = base
                    memmove(buf, buf + filled - overlap, overlap)
                    base += filled - overlap
                    filled = overlap
                }
            }
            let got = read(fd, buf + filled, cap - filled)
            if got <= 0 { eof = true } else { filled += got }
            var start = 0
            if discarding {
                let nl = memchr(buf, 0x0A, filled)
                let end = nl.map { UnsafePointer(buf).distance(to: $0.assumingMemoryBound(to: UInt8.self)) } ?? filled
                if claude, filter.matches(buf, end) {
                    lseek(fd, off_t(lineAt), SEEK_SET)
                    filled = 0
                    base = lineAt
                    discarding = false
                    keepWhole = true
                    eof = false
                    continue
                }
                if nl == nil {
                    if eof {
                        // Unfinished long line: try again from its start next time.
                        base = lineAt
                        filled = 0
                    } else {
                        memmove(buf, buf + filled - overlap, overlap)
                        base += filled - overlap
                        filled = overlap
                    }
                    continue
                }
                discarding = false
                start = end + 1
            }
            while start < filled {
                guard let nl = memchr(buf + start, 0x0A, filled - start) else { break }
                let end = UnsafePointer(buf).distance(to: nl.assumingMemoryBound(to: UInt8.self))
                if end > start { _ = visit(buf + start, end - start) }
                start = end + 1
                keepWhole = false
            }
            if eof, start < filled {
                // No trailing newline: the line may still be being written. Take it only if it is complete JSON.
                if visit(buf + start, filled - start) == true { start = filled }
            }
            if start > 0 {
                if start < filled { memmove(buf, buf + start, filled - start) }
                filled -= start
                base += start
            }
        }
        c.project = project
        c.codexModel = codexModel
        c.offset = base
        c.mtime = f.mtime
        c.size = f.size
        return c
    }

    // MARK: Claude

    /// Claude Code: one line per assistant content block; `message.usage` holds the request's tokens.
    private func claudeLine(_ p: UnsafePointer<UInt8>, _ n: Int, _ project: inout String?, _ c: inout LogScanner.CachedFile) -> Bool {
        var r = JSONReader(p, n)
        var type: String?, timestamp: String?, cwd: String?
        var requestID: String?
        var model: String?
        var idRange: Range<Int>?
        var u = Usage()
        var hasUsage = false
        var hasMessage = false
        let ok = r.object { r, key in
            if r.equals(key, "type") { type = r.text() }
            else if r.equals(key, "timestamp") { timestamp = r.text() }
            else if r.equals(key, "requestId") { requestID = r.text() }
            else if r.equals(key, "cwd") { cwd = r.text() }
            else if r.equals(key, "message") {
                r.skipSpace()
                guard r.i < r.n, r.p[r.i] == 0x7B else { return r.skipValue() }
                hasMessage = true
                return r.object { r, key in
                    if r.equals(key, "id") {
                        r.skipSpace()
                        if r.i < r.n, r.p[r.i] == 0x22 {
                            guard let range = r.string() else { return false }
                            idRange = range
                            return true
                        }
                        return r.skipValue()
                    }
                    if r.equals(key, "model") { model = r.text(); return true }
                    if r.equals(key, "usage") {
                        r.skipSpace()
                        guard r.i < r.n, r.p[r.i] == 0x7B else { return r.skipValue() }
                        hasUsage = true
                        return u.read(&r)
                    }
                    return r.skipValue()
                }
            }
            else { return r.skipValue() }
            return r.i <= r.n
        }
        guard ok else { return false }
        if project == nil, let cwd, !cwd.isEmpty { project = intern(LogScanner.projectPath(cwd)) }
        guard type == "assistant", hasMessage, hasUsage, let rawModel = model, !rawModel.hasPrefix("<"),
              let when = date(timestamp) else { return true }
        var t = TokenBucket()
        t.input = u.input
        t.cacheRead = u.cacheRead
        t.output = u.output
        if u.hasCreation {
            t.cacheWrite5m = u.write5m
            t.cacheWrite1h = u.write1h
            let rest = u.creation - t.cacheWrite5m - t.cacheWrite1h
            if rest > 0 { t.cacheWrite5m += rest }
        } else {
            t.cacheWrite5m = u.creation
        }
        guard t.total > 0 else { return true }
        var h = Fnv.feed(Fnv.start, "c:")
        if let range = idRange {
            if memchr(p + range.lowerBound, 0x5C, range.count) == nil {
                h = Fnv.feed(h, p + range.lowerBound, range.count)
            } else {
                h = Fnv.feed(h, r.decode(range))
            }
        } else {
            h = Fnv.feed(h, UUID().uuidString)
        }
        h = Fnv.feed(h, ":")
        h = Fnv.feed(h, requestID ?? "")
        c.records.append(UsageRecord(key: h, date: when, model: intern(Catalog.normalize(rawModel)), tokens: t, project: project ?? ""))
        return true
    }

    private struct Usage {
        var input = 0.0, cacheRead = 0.0, output = 0.0, creation = 0.0
        var write5m = 0.0, write1h = 0.0
        var hasCreation = false

        mutating func read(_ r: inout JSONReader) -> Bool {
            var u = self
            let ok = r.object { r, key in
                if r.equals(key, "input_tokens") { guard let v = r.number() else { return false }; u.input = v }
                else if r.equals(key, "cache_read_input_tokens") { guard let v = r.number() else { return false }; u.cacheRead = v }
                else if r.equals(key, "output_tokens") { guard let v = r.number() else { return false }; u.output = v }
                else if r.equals(key, "cache_creation_input_tokens") { guard let v = r.number() else { return false }; u.creation = v }
                else if r.equals(key, "cache_creation") {
                    r.skipSpace()
                    guard r.i < r.n, r.p[r.i] == 0x7B else { return r.skipValue() }
                    u.hasCreation = true
                    return r.object { r, key in
                        if r.equals(key, "ephemeral_5m_input_tokens") { guard let v = r.number() else { return false }; u.write5m = v; return true }
                        if r.equals(key, "ephemeral_1h_input_tokens") { guard let v = r.number() else { return false }; u.write1h = v; return true }
                        return r.skipValue()
                    }
                }
                else { return r.skipValue() }
                return true
            }
            self = u
            return ok
        }
    }

    // MARK: Codex

    /// Codex: `token_usage_record` lines carry per-response usage. `input_tokens` includes cached tokens.
    private func codexLine(_ p: UnsafePointer<UInt8>, _ n: Int, _ project: inout String?, _ current: inout String?,
                           _ c: inout LogScanner.CachedFile) -> Bool {
        var r = JSONReader(p, n)
        var type: String?, timestamp: String?
        var model: String?, cwd: String?
        var responseID: String?
        var input = 0.0, cached = 0.0, written = 0.0, output = 0.0
        var hasUsage = false
        var hasPayload = false
        let ok = r.object { r, key in
            if r.equals(key, "type") { type = r.text(); return true }
            if r.equals(key, "timestamp") { timestamp = r.text(); return true }
            guard r.equals(key, "payload") else { return r.skipValue() }
            r.skipSpace()
            guard r.i < r.n, r.p[r.i] == 0x7B else { return r.skipValue() }
            hasPayload = true
            return r.object { r, key in
                if r.equals(key, "model") { model = r.text(); return true }
                if r.equals(key, "cwd") { cwd = r.text(); return true }
                if r.equals(key, "response_id") { responseID = r.text(); return true }
                if r.equals(key, "usage") {
                    r.skipSpace()
                    guard r.i < r.n, r.p[r.i] == 0x7B else { return r.skipValue() }
                    hasUsage = true
                    return r.object { r, key in
                        if r.equals(key, "input_tokens") { guard let v = r.number() else { return false }; input = v }
                        else if r.equals(key, "cached_input_tokens") { guard let v = r.number() else { return false }; cached = v }
                        else if r.equals(key, "cache_write_input_tokens") { guard let v = r.number() else { return false }; written = v }
                        else if r.equals(key, "output_tokens") { guard let v = r.number() else { return false }; output = v }
                        else { return r.skipValue() }
                        return true
                    }
                }
                return r.skipValue()
            }
        }
        guard ok else { return false }
        guard hasPayload else { return true }
        if project == nil, let cwd, !cwd.isEmpty { project = intern(LogScanner.projectPath(cwd)) }
        switch type {
        case "turn_context", "session_meta":
            if let m = model, !m.isEmpty { current = m }
        case "token_usage_record":
            guard hasUsage, let when = date(timestamp) else { return true }
            let used = model ?? current ?? "codex-unknown"
            var t = TokenBucket()
            t.cacheRead = cached
            t.cacheWrite5m = written
            t.input = max(0, input - cached - written)
            t.output = output
            guard t.total > 0 else { return true }
            let h = Fnv.feed(Fnv.feed(Fnv.start, "x:"), responseID ?? UUID().uuidString)
            c.records.append(UsageRecord(key: h, date: when, model: intern(Catalog.normalize(used)), tokens: t, project: project ?? ""))
        default:
            break
        }
        return true
    }
}
