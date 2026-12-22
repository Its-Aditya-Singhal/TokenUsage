import Foundation
import Testing
@testable import TokenUsage

/// A throw-away pair of log roots.
final class LogDir {
    let base: URL
    let claude: URL
    let codex: URL
    var roots: LogScanner.Roots { .init(claude: [claude.path], codex: [codex.path]) }

    init() {
        base = FileManager.default.temporaryDirectory.appendingPathComponent("tu-test-" + UUID().uuidString)
        claude = base.appendingPathComponent("claude/projects")
        codex = base.appendingPathComponent("codex/sessions")
        try? FileManager.default.createDirectory(at: claude, withIntermediateDirectories: true)
        try? FileManager.default.createDirectory(at: codex, withIntermediateDirectories: true)
    }
    deinit { try? FileManager.default.removeItem(at: base) }

    func claudeFile(_ name: String = "s1.jsonl") -> URL {
        let dir = claude.appendingPathComponent("p")
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir.appendingPathComponent(name)
    }
    func codexFile(_ name: String = "r1.jsonl") -> URL { codex.appendingPathComponent(name) }

    func write(_ text: String, to url: URL) {
        try? text.write(to: url, atomically: false, encoding: .utf8)
    }
    func append(_ text: String, to url: URL) {
        let h = try! FileHandle(forWritingTo: url)
        h.seekToEndOfFile()
        h.write(Data(text.utf8))
        try? h.close()
    }

    static func stamp(_ ago: TimeInterval = 600) -> String {
        let f = ISO8601DateFormatter()
        f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return f.string(from: Date().addingTimeInterval(-ago))
    }

    static func claudeLine(id: String, model: String = "claude-opus-5-5", input: Int = 10, output: Int = 5,
                           cwd: String? = "/Users/demo/code/web-app", ago: TimeInterval = 600, req: String = "r") -> String {
        let c = cwd.map { "\"cwd\":\"\($0)\"," } ?? ""
        return "{\"type\":\"assistant\",\(c)\"timestamp\":\"\(stamp(ago))\",\"requestId\":\"\(req)\",\"message\":{\"id\":\"\(id)\",\"model\":\"\(model)\",\"usage\":{\"input_tokens\":\(input),\"output_tokens\":\(output)}}}\n"
    }

    static func codexContext(model: String, cwd: String = "/Users/demo/code/api") -> String {
        "{\"type\":\"turn_context\",\"timestamp\":\"\(stamp())\",\"payload\":{\"model\":\"\(model)\",\"cwd\":\"\(cwd)\"}}\n"
    }
    static func codexUsage(id: String, input: Int = 100, cached: Int = 40, output: Int = 10) -> String {
        "{\"type\":\"token_usage_record\",\"timestamp\":\"\(stamp())\",\"payload\":{\"response_id\":\"\(id)\",\"usage\":{\"input_tokens\":\(input),\"cached_input_tokens\":\(cached),\"output_tokens\":\(output)}}}\n"
    }
}

func scan(_ s: LogScanner, _ paths: Set<String>? = nil) async -> ScanResult {
    await withCheckedContinuation { c in s.scan(paths: paths) { c.resume(returning: $0) } }
}

struct ScannerTests {
    @Test func fastDateMatchesFormatter() {
        let f = ISO8601DateFormatter()
        f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        for s in ["2026-03-08T07:30:12.345Z", "2024-02-29T23:59:59.999Z", "1999-12-31T00:00:00.000Z", "2026-11-01T05:00:00.5Z"] {
            #expect(abs(LogScanner.fastDate(s)!.timeIntervalSince(f.date(from: s)!)) < 1e-6)
        }
        #expect(abs(LogScanner.fastDate("2026-03-08T07:30:12Z")!.timeIntervalSince(ISO8601DateFormatter().date(from: "2026-03-08T07:30:12Z")!)) < 1e-6)
        #expect(LogScanner.fastDate("2026-03-08T07:30:12+01:00") == nil)
        #expect(LogScanner.fastDate("garbage") == nil)
    }

    @Test func defaultRootsFollowEnvironment() {
        let r = LogScanner.defaultRoots(env: ["CLAUDE_CONFIG_DIR": "/a,/b", "CODEX_HOME": "/c"], home: "/h")
        #expect(r.claude == ["/h/.claude/projects", "/h/.config/claude/projects", "/a/projects", "/b/projects"])
        #expect(r.codex == ["/c/sessions", "/c/archived_sessions"])
        #expect(LogScanner.defaultRoots(env: [:], home: "/h").codex == ["/h/.codex/sessions", "/h/.codex/archived_sessions"])
    }

    @Test func missingRootsAreFine() async {
        let s = LogScanner(roots: .init(claude: ["/nonexistent/a/projects"], codex: ["/nonexistent/b"]))
        let r = await scan(s)
        #expect(r.records.isEmpty && r.files == 0)
    }

    @Test func readsClaudeAndCodexWithProjects() async {
        let d = LogDir()
        d.write(LogDir.claudeLine(id: "m1") + LogDir.claudeLine(id: "m2", cwd: "/Users/demo/code/web-app/.claude/worktrees/feat-x"), to: d.claudeFile())
        d.write(LogDir.codexContext(model: "gpt-6.3-astra") + LogDir.codexUsage(id: "x1"), to: d.codexFile())
        let r = await scan(LogScanner(roots: d.roots))
        #expect(r.files == 2 && r.records.count == 3)
        let claude = r.records.filter { $0.model == "claude-opus-5-5" }
        // The first cwd of the file names the project.
        #expect(claude.allSatisfy { $0.project == "/Users/demo/code/web-app" })
        let gpt = r.records.first { $0.model == "gpt-6.3-astra" }!
        #expect(gpt.project == "/Users/demo/code/api")
        #expect(gpt.tokens.cacheRead == 40 && gpt.tokens.input == 60 && gpt.tokens.output == 10)
    }

    @Test func worktreePathsAreCut() {
        #expect(LogScanner.projectPath("/Users/demo/code/app/.claude/worktrees/feat") == "/Users/demo/code/app")
        #expect(LogScanner.projectPath("/Users/demo/code/app/.claude/worktrees") == "/Users/demo/code/app")
        #expect(LogScanner.projectPath("/Users/demo/code/app") == "/Users/demo/code/app")
    }

    @Test func worktreeCwdInFile() async {
        let d = LogDir()
        d.write(LogDir.claudeLine(id: "m1", cwd: "/Users/demo/app/.claude/worktrees/x"), to: d.claudeFile())
        let r = await scan(LogScanner(roots: d.roots))
        #expect(r.records.first?.project == "/Users/demo/app")
    }

    @Test func projectStringsAreShared() async {
        let d = LogDir()
        var text = ""
        var other = ""
        for i in 0..<20 {
            text += LogDir.claudeLine(id: "a\(i)")
            other += LogDir.claudeLine(id: "b\(i)")
        }
        d.write(text, to: d.claudeFile())
        d.write(other, to: d.claudeFile("s2.jsonl"))
        let r = await scan(LogScanner(roots: d.roots))
        #expect(r.records.count == 40)
        #expect(Set(r.records.map(\.project)).count == 1)
    }

    @Test func appendedLinesAreAppliedIncrementally() async {
        let d = LogDir()
        let f = d.claudeFile()
        d.write(LogDir.claudeLine(id: "m1"), to: f)
        let s = LogScanner(roots: d.roots)
        let first = await scan(s)
        #expect(first.records.count == 1 && first.changed)
        let quiet = await scan(s, [f.path])
        #expect(!quiet.changed && quiet.records.count == 1)
        d.append(LogDir.claudeLine(id: "m2") + LogDir.claudeLine(id: "m3"), to: f)
        let second = await scan(s, [f.path])
        #expect(second.changed && second.records.count == 3)
        // A full scan agrees.
        let full = await scan(s)
        #expect(full.records.count == 3 && !full.changed)
    }

    @Test func partialLastLineWaitsForItsNewline() async {
        let d = LogDir()
        let f = d.claudeFile()
        let line = LogDir.claudeLine(id: "m2")
        let cut = line.index(line.startIndex, offsetBy: line.count / 2)
        d.write(LogDir.claudeLine(id: "m1") + String(line[..<cut]), to: f)
        let s = LogScanner(roots: d.roots)
        #expect(await scan(s).records.count == 1)
        d.append(String(line[cut...]), to: f)
        #expect(await scan(s, [f.path]).records.count == 2)
        d.append(LogDir.claudeLine(id: "m3"), to: f)
        #expect(await scan(s, [f.path]).records.count == 3)
    }

    @Test func duplicateIdsKeepTheMostCompleteCopy() async {
        let d = LogDir()
        d.write(LogDir.claudeLine(id: "dup", output: 5), to: d.claudeFile("a.jsonl"))
        d.write(LogDir.claudeLine(id: "dup", output: 500), to: d.claudeFile("b.jsonl"))
        let s = LogScanner(roots: d.roots)
        let r = await scan(s)
        #expect(r.records.count == 1 && r.records[0].tokens.output == 500)
        // A later, fuller copy replaces the earlier one incrementally.
        let c = d.claudeFile("c.jsonl")
        d.write(LogDir.claudeLine(id: "dup", output: 900), to: c)
        let r2 = await scan(s, [c.path])
        #expect(r2.records.count == 1 && r2.records[0].tokens.output == 900)
        // And a smaller one does not.
        d.append(LogDir.claudeLine(id: "dup", output: 1), to: c)
        #expect(await scan(s, [c.path]).records[0].tokens.output == 900)
    }

    @Test func replacedFileDropsItsOldRecords() async {
        let d = LogDir()
        let f = d.claudeFile()
        d.write(LogDir.claudeLine(id: "a") + LogDir.claudeLine(id: "b") + LogDir.claudeLine(id: "c"), to: f)
        let s = LogScanner(roots: d.roots)
        #expect(await scan(s).records.count == 3)
        try? FileManager.default.removeItem(at: f)
        d.write(LogDir.claudeLine(id: "z"), to: f)
        let r = await scan(s, [f.path])
        #expect(r.records.count == 1 && r.changed)
        // Truncated in place.
        d.write(LogDir.claudeLine(id: "y"), to: f)
        let r2 = await scan(s, [f.path])
        #expect(r2.records.count == 1)
    }

    @Test func deletedFileDropsItsRecords() async {
        let d = LogDir()
        let a = d.claudeFile("a.jsonl"), b = d.claudeFile("b.jsonl")
        d.write(LogDir.claudeLine(id: "a"), to: a)
        d.write(LogDir.claudeLine(id: "b"), to: b)
        let s = LogScanner(roots: d.roots)
        #expect(await scan(s).records.count == 2)
        try? FileManager.default.removeItem(at: a)
        let viaPath = await scan(s, [a.path])
        #expect(viaPath.records.count == 1 && viaPath.files == 1)
        try? FileManager.default.removeItem(at: b)
        let viaFull = await scan(s)
        #expect(viaFull.records.isEmpty && viaFull.files == 0)
    }

    @Test func newFilesAppearViaPaths() async {
        let d = LogDir()
        let s = LogScanner(roots: d.roots)
        #expect(await scan(s).records.isEmpty)
        let f = d.codexFile("new.jsonl")
        d.write(LogDir.codexContext(model: "gpt-6.3-astra") + LogDir.codexUsage(id: "n1"), to: f)
        #expect(await scan(s, [f.path]).records.count == 1)
        // Paths outside the roots are ignored.
        #expect(await scan(s, ["/etc/hosts.jsonl"]).files == 1)
    }

    @Test func codexModelCarriesIntoAppendedLines() async {
        let d = LogDir()
        let f = d.codexFile()
        d.write(LogDir.codexContext(model: "gpt-6.2-astra") + LogDir.codexUsage(id: "x1"), to: f)
        let s = LogScanner(roots: d.roots)
        #expect(await scan(s).records.first?.model == "gpt-6.2-astra")
        d.append(LogDir.codexUsage(id: "x2"), to: f)
        let r = await scan(s, [f.path])
        #expect(r.records.count == 2 && r.records.allSatisfy { $0.model == "gpt-6.2-astra" && $0.project == "/Users/demo/code/api" })
        d.append(LogDir.codexContext(model: "gpt-6.3-astra") + LogDir.codexUsage(id: "x3"), to: f)
        let r2 = await scan(s, [f.path])
        #expect(r2.records.first { $0.model == "gpt-6.3-astra" } != nil && r2.records.count == 3)
    }

    @Test func oldRecordsAreLeftOut() async {
        let d = LogDir()
        d.write(LogDir.claudeLine(id: "old", ago: 40 * 86_400) + LogDir.claudeLine(id: "new"), to: d.claudeFile())
        let r = await scan(LogScanner(roots: d.roots))
        #expect(r.records.count == 1)
    }
}

struct ScannerSpeedPathTests {
    private func big(_ n: Int) -> String { String(repeating: "x", count: n) }

    @Test func duplicateWinnerDoesNotDependOnFileOrder() async {
        // Same response in two files with equal totals but different working directories.
        func run(first: String, second: String) async -> UsageRecord {
            let d = LogDir()
            d.write(LogDir.claudeLine(id: "dup", output: 50, cwd: "/Users/demo/code/alpha"), to: d.claudeFile(first))
            d.write(LogDir.claudeLine(id: "dup", output: 50, cwd: "/Users/demo/code/beta"), to: d.claudeFile(second))
            return await scan(LogScanner(roots: d.roots)).records[0]
        }
        let a = await run(first: "a.jsonl", second: "b.jsonl")
        let b = await run(first: "b.jsonl", second: "a.jsonl")
        #expect(a.project == b.project)
    }

    @Test func manyFilesReadConcurrentlyGiveTheSameRecords() async {
        let d = LogDir()
        var expected = 0
        for f in 0..<24 {
            var text = ""
            for i in 0..<400 {
                // Some ids repeat across files.
                let id = i % 5 == 0 ? "shared\(i)" : "f\(f)-\(i)"
                text += LogDir.claudeLine(id: id, input: 10 + i, output: 5, ago: Double(60 + i)).replacingOccurrences(of: "\"cwd\"", with: "\"pad\":\"\(big(900))\",\"cwd\"")
            }
            d.write(text, to: d.claudeFile("s\(f).jsonl"))
        }
        expected = 24 * 320 + 80
        let r = await scan(LogScanner(roots: d.roots))
        #expect(r.files == 24 && r.records.count == expected)
        // Keys are unique.
        #expect(Set(r.records.map(\.key)).count == expected)
    }

    @Test func partialResultsArriveFirstAndAreFlagged() async {
        let d = LogDir()
        var text = ""
        for i in 0..<300 { text += LogDir.claudeLine(id: "x\(i)").replacingOccurrences(of: "\"cwd\"", with: "\"pad\":\"\(big(2000))\",\"cwd\"") }
        for f in 0..<12 {
            let url = d.claudeFile("s\(f).jsonl")
            d.write(text.replacingOccurrences(of: "\"x", with: "\"f\(f)-"), to: url)
            // Only the first file is recent; the rest are older than the early-delivery windows.
            if f > 0 { try? FileManager.default.setAttributes([.modificationDate: Date().addingTimeInterval(-20 * 86400)], ofItemAtPath: url.path) }
        }
        let parts = Collector<ScanResult>()
        let s = LogScanner(roots: d.roots)
        let final: ScanResult = await withCheckedContinuation { c in
            s.scan(paths: nil, partial: { parts.add($0) }) { c.resume(returning: $0) }
        }
        #expect(!final.partial && final.records.count == 12 * 300)
        // The one recent file is delivered first.
        #expect(!parts.all.isEmpty)
        #expect(parts.all.allSatisfy { $0.partial && $0.records.count < final.records.count })
        // A second scan never reports partials.
        let again = Collector<ScanResult>()
        let r2: ScanResult = await withCheckedContinuation { c in
            s.scan(paths: nil, partial: { again.add($0) }) { c.resume(returning: $0) }
        }
        #expect(again.all.isEmpty && !r2.partial)
    }

    @Test func overlongLinesAreSkippedOrKeptCorrectly() async {
        let d = LogDir()
        let huge = big(5 << 20)
        let skipped = "{\"type\":\"user\",\"message\":{\"content\":\"\(huge)\"}}\n"
        // A matching line longer than the read buffer is still read whole.
        let kept = LogDir.claudeLine(id: "long", output: 77).replacingOccurrences(of: "\"cwd\"", with: "\"pad\":\"\(huge)\",\"cwd\"")
        d.write(LogDir.claudeLine(id: "a") + skipped + kept + skipped + LogDir.claudeLine(id: "z"), to: d.claudeFile())
        // Codex: a long line of another type is dropped, then a usage line is read.
        let codexHuge = "{\"timestamp\":\"\(LogDir.stamp())\",\"type\":\"compacted\",\"payload\":{\"x\":\"\(huge)\",\"y\":\"token_usage_record\"}}\n"
        d.write(LogDir.codexContext(model: "gpt-6.3-astra") + codexHuge + LogDir.codexUsage(id: "x1"), to: d.codexFile())
        let r = await scan(LogScanner(roots: d.roots))
        #expect(r.records.count == 4)
        #expect(r.records.contains { $0.tokens.output == 77 })
        #expect(r.records.contains { $0.model == "gpt-6.3-astra" })
    }

    @Test func escapesAndLookalikesInTextAreIgnored() async {
        let d = LogDir()
        let text = "{\"type\":\"assistant\",\"cwd\":\"/Users/demo/caf\\u00e9\",\"timestamp\":\"\(LogDir.stamp())\",\"requestId\":\"r\",\"message\":{\"id\":\"m\\\"1\",\"model\":\"claude-opus-5-5\",\"content\":[{\"type\":\"text\",\"text\":\"said \\\"usage\\\":{\\\"input_tokens\\\":999999}\"}],\"usage\":{\"input_tokens\":12,\"output_tokens\":3.0,\"cache_read_input_tokens\":null,\"cache_creation_input_tokens\":\"7\"}}}\n"
        d.write(text, to: d.claudeFile())
        let r = await scan(LogScanner(roots: d.roots))
        #expect(r.records.count == 1)
        #expect(r.records[0].tokens.input == 12 && r.records[0].tokens.output == 3 && r.records[0].tokens.cacheRead == 0)
        #expect(r.records[0].tokens.cacheWrite5m == 0)
        #expect(r.records[0].project == "/Users/demo/café")
    }

    @Test func truncatedLinesAreNotConsumed() async {
        let d = LogDir()
        let f = d.claudeFile()
        d.write(LogDir.claudeLine(id: "a") + "{\"type\":\"assistant\",\"message\":{\"usage\":{\"input_tokens\":5", to: f)
        let s = LogScanner(roots: d.roots)
        #expect(await scan(s).records.count == 1)
        d.append(",\"output_tokens\":1}}}", to: f)
        // Still no newline, but now it is whole JSON; it lacks model so it adds nothing, and must not crash or loop.
        #expect(await scan(s, [f.path]).records.count == 1)
    }
}
