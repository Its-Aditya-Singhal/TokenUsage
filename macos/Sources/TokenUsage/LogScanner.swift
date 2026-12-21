import Foundation

struct UsageRecord: Sendable {
    let key: String
    let date: Date
    let model: String
    let tokens: TokenBucket
}

struct ScanResult: Sendable {
    let records: [UsageRecord]
    let files: Int
    let duration: TimeInterval
    /// false when no log changed since the previous scan; `records` is then the previous result.
    let changed: Bool
}

/// Reads token usage from local Claude Code and Codex logs.
/// Logs are append-only, so a file that grew is parsed only from where the last scan stopped.
final class LogScanner: @unchecked Sendable {
    private struct CachedFile {
        var inode: UInt64
        var mtime: Date
        var size: Int
        /// Bytes consumed so far: everything up to and including the last complete line.
        var offset: Int
        var records: [UsageRecord]
        /// Codex: the model named by the latest `turn_context`, carried into appended lines.
        var codexModel: String?
    }

    private let queue = DispatchQueue(label: "TokenUsage.LogScanner", qos: .utility)
    private var cache: [String: CachedFile] = [:]
    private var lastRecords: [UsageRecord] = []
    private var hasScanned = false
    private let window: TimeInterval = 31 * 86_400
    private let decoder = JSONDecoder()

    func scan(completion: @escaping @Sendable (ScanResult) -> Void) {
        queue.async { [self] in
            let started = Date()
            let cutoff = started.addingTimeInterval(-window)
            var seenPaths = Set<String>()
            var changed = !hasScanned

            let files = logFiles(modifiedAfter: cutoff)
            for f in files {
                seenPaths.insert(f.path)
                if var c = cache[f.path], c.inode == f.inode, f.size >= c.offset {
                    guard c.mtime != f.mtime || c.size != f.size else { continue }
                    // Same file, grown: parse only the appended bytes.
                    autoreleasepool { parse(f, into: &c) }
                    cache[f.path] = c
                } else {
                    var c = CachedFile(inode: f.inode, mtime: f.mtime, size: 0, offset: 0, records: [], codexModel: nil)
                    autoreleasepool { parse(f, into: &c) }
                    cache[f.path] = c
                }
                changed = true
            }
            if cache.count != seenPaths.count {
                cache = cache.filter { seenPaths.contains($0.key) }
                changed = true
            }

            if changed {
                var merged: [String: UsageRecord] = [:]
                merged.reserveCapacity(lastRecords.count + 256)
                for c in cache.values {
                    for r in c.records where r.date >= cutoff {
                        // The same response is often logged more than once; keep the most complete copy.
                        if let old = merged[r.key], old.tokens.total >= r.tokens.total { continue }
                        merged[r.key] = r
                    }
                }
                lastRecords = Array(merged.values)
                hasScanned = true
            }
            completion(ScanResult(records: lastRecords, files: files.count,
                                  duration: Date().timeIntervalSince(started), changed: changed))
        }
    }

    private func parse(_ f: LogFile, into c: inout CachedFile) {
        guard let data = try? Data(contentsOf: f.url, options: .alwaysMapped) else { return }
        let end: Int
        switch f.kind {
        case .claude:
            end = forEachLine(data, from: c.offset, markers: ["\"usage\""]) { line in
                guard let obj = try? decoder.decode(ClaudeLine.self, from: line) else { return false }
                if let r = claudeRecord(obj) { c.records.append(r) }
                return true
            }
        case .codex:
            var model = c.codexModel
            end = forEachLine(data, from: c.offset, markers: ["token_usage_record", "\"turn_context\"", "\"session_meta\""]) { line in
                guard let obj = try? decoder.decode(CodexLine.self, from: line) else { return false }
                if let r = codexRecord(obj, model: &model) { c.records.append(r) }
                return true
            }
            c.codexModel = model
        }
        c.offset = end
        c.mtime = f.mtime
        c.size = f.size
    }

    // MARK: files

    private enum Kind { case claude, codex }

    private struct LogFile {
        let url: URL
        let path: String
        let kind: Kind
        let mtime: Date
        let size: Int
        let inode: UInt64
    }

    private func logFiles(modifiedAfter cutoff: Date) -> [LogFile] {
        let fm = FileManager.default
        let home = fm.homeDirectoryForCurrentUser
        let env = ProcessInfo.processInfo.environment

        var claudeRoots = [home.appendingPathComponent(".claude/projects"),
                           home.appendingPathComponent(".config/claude/projects")]
        if let dirs = env["CLAUDE_CONFIG_DIR"] {
            for d in dirs.split(separator: ",") {
                claudeRoots.append(URL(fileURLWithPath: String(d)).appendingPathComponent("projects"))
            }
        }
        let codexHome = env["CODEX_HOME"].map { URL(fileURLWithPath: $0) } ?? home.appendingPathComponent(".codex")
        let codexRoots = [codexHome.appendingPathComponent("sessions"),
                          codexHome.appendingPathComponent("archived_sessions")]

        let keys: [URLResourceKey] = [.contentModificationDateKey, .isRegularFileKey, .fileSizeKey]
        var out: [LogFile] = []
        var seen = Set<String>()
        func collect(_ roots: [URL], _ kind: Kind) {
            for root in roots {
                guard let e = fm.enumerator(at: root, includingPropertiesForKeys: keys, options: [.skipsHiddenFiles]) else { continue }
                for case let url as URL in e where url.pathExtension == "jsonl" {
                    guard let v = try? url.resourceValues(forKeys: Set(keys)), v.isRegularFile == true,
                          let mtime = v.contentModificationDate, mtime >= cutoff else { continue }
                    let path = url.resolvingSymlinksInPath().path
                    guard seen.insert(path).inserted else { continue }
                    var st = stat()
                    let inode: UInt64 = stat(path, &st) == 0 ? UInt64(st.st_ino) : 0
                    out.append(LogFile(url: url, path: path, kind: kind, mtime: mtime, size: v.fileSize ?? 0, inode: inode))
                }
            }
        }
        collect(claudeRoots, .claude)
        collect(codexRoots, .codex)
        return out
    }

    // MARK: parsing

    private let isoFrac: ISO8601DateFormatter = {
        let f = ISO8601DateFormatter()
        f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return f
    }()
    private let iso = ISO8601DateFormatter()

    private func date(_ s: String?) -> Date? {
        guard let s else { return nil }
        return isoFrac.date(from: s) ?? iso.date(from: s)
    }

    /// A number that decodes to 0 instead of failing the whole line.
    private struct Num: Decodable {
        let v: Double
        init(from d: Decoder) throws {
            v = (try? d.singleValueContainer().decode(Double.self)) ?? 0
        }
    }

    // Only the fields we read are declared, so the decoder skips message content without building objects for it.
    private struct ClaudeLine: Decodable {
        struct Message: Decodable {
            struct Usage: Decodable {
                struct Creation: Decodable {
                    let ephemeral_5m_input_tokens: Num?
                    let ephemeral_1h_input_tokens: Num?
                }
                let input_tokens: Num?
                let cache_read_input_tokens: Num?
                let output_tokens: Num?
                let cache_creation_input_tokens: Num?
                let cache_creation: Creation?
            }
            let id: String?
            let model: String?
            let usage: Usage?
        }
        let type: String?
        let timestamp: String?
        let requestId: String?
        let message: Message?
    }

    private struct CodexLine: Decodable {
        struct Payload: Decodable {
            struct Usage: Decodable {
                let input_tokens: Num?
                let cached_input_tokens: Num?
                let cache_write_input_tokens: Num?
                let output_tokens: Num?
            }
            let model: String?
            let response_id: String?
            let usage: Usage?
        }
        let type: String?
        let timestamp: String?
        let payload: Payload?
    }

    /// Claude Code: one line per assistant content block; `message.usage` holds the request's tokens.
    private func claudeRecord(_ obj: ClaudeLine) -> UsageRecord? {
        guard obj.type == "assistant",
              let msg = obj.message,
              let rawModel = msg.model, !rawModel.hasPrefix("<"),
              let u = msg.usage,
              let when = date(obj.timestamp) else { return nil }
        var t = TokenBucket()
        t.input = u.input_tokens?.v ?? 0
        t.cacheRead = u.cache_read_input_tokens?.v ?? 0
        t.output = u.output_tokens?.v ?? 0
        let creation = u.cache_creation_input_tokens?.v ?? 0
        if let cc = u.cache_creation {
            t.cacheWrite5m = cc.ephemeral_5m_input_tokens?.v ?? 0
            t.cacheWrite1h = cc.ephemeral_1h_input_tokens?.v ?? 0
            let rest = creation - t.cacheWrite5m - t.cacheWrite1h
            if rest > 0 { t.cacheWrite5m += rest }
        } else {
            t.cacheWrite5m = creation
        }
        guard t.total > 0 else { return nil }
        let id = msg.id ?? UUID().uuidString
        return UsageRecord(key: "c:\(id):\(obj.requestId ?? "")", date: when, model: Catalog.normalize(rawModel), tokens: t)
    }

    /// Codex: `token_usage_record` lines carry per-response usage. `input_tokens` includes cached tokens.
    private func codexRecord(_ obj: CodexLine, model current: inout String?) -> UsageRecord? {
        guard let p = obj.payload else { return nil }
        switch obj.type {
        case "turn_context", "session_meta":
            if let m = p.model, !m.isEmpty { current = m }
            return nil
        case "token_usage_record":
            guard let u = p.usage, let when = date(obj.timestamp) else { return nil }
            let model = p.model ?? current ?? "codex-unknown"
            let input = u.input_tokens?.v ?? 0
            let cached = u.cached_input_tokens?.v ?? 0
            let written = u.cache_write_input_tokens?.v ?? 0
            var t = TokenBucket()
            t.cacheRead = cached
            t.cacheWrite5m = written
            t.input = max(0, input - cached - written)
            t.output = u.output_tokens?.v ?? 0
            guard t.total > 0 else { return nil }
            let id = p.response_id ?? UUID().uuidString
            return UsageRecord(key: "x:\(id)", date: when, model: Catalog.normalize(model), tokens: t)
        default:
            return nil
        }
    }

    /// Calls `body` for each line after `from` that contains any of `markers`; `body` returns whether the line was valid JSON.
    /// Returns the offset just past the last complete line, where the next incremental parse should start.
    private func forEachLine(_ data: Data, from: Int, markers: [String], _ body: (Data) -> Bool) -> Int {
        let needles = markers.map { Array($0.utf8) }
        return data.withUnsafeBytes { (raw: UnsafeRawBufferPointer) -> Int in
            guard let base = raw.baseAddress else { return from }
            let count = raw.count
            var start = min(from, count)
            func visit(_ start: Int, _ len: Int) -> Bool? {
                for n in needles {
                    let hit = n.withUnsafeBytes { nb in memmem(base + start, len, nb.baseAddress, nb.count) }
                    if hit != nil {
                        return autoreleasepool {
                            body(Data(bytesNoCopy: UnsafeMutableRawPointer(mutating: base + start), count: len, deallocator: .none))
                        }
                    }
                }
                return nil
            }
            while start < count {
                guard let nl = memchr(base + start, 0x0A, count - start) else {
                    // No trailing newline: the line may still be being written. Take it only if it is complete JSON.
                    if visit(start, count - start) == true { start = count }
                    break
                }
                let end = base.distance(to: UnsafeRawPointer(nl))
                if end > start { _ = visit(start, end - start) }
                start = end + 1
            }
            return start
        }
    }
}
