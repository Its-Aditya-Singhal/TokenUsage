import Foundation
import Testing
@testable import TokenUsage

struct WatcherTests {
    private func temp() -> URL {
        let u = FileManager.default.temporaryDirectory.appendingPathComponent("tu-watch-" + UUID().uuidString)
        try? FileManager.default.createDirectory(at: u, withIntermediateDirectories: true)
        return u
    }

    @Test func reportsAChangedJsonlFile() throws {
        let root = temp()
        defer { try? FileManager.default.removeItem(at: root) }
        let got = Collector<Set<String>?>()
        let w = LogWatcher(roots: [root.path], latency: 0.3) { got.add($0) }
        w.start()
        defer { w.stop() }
        Thread.sleep(forTimeInterval: 0.3)
        let dir = root.appendingPathComponent("proj")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let f = dir.appendingPathComponent("a.jsonl")
        try "x\n".write(to: f, atomically: false, encoding: .utf8)
        try "y\n".write(to: dir.appendingPathComponent("ignored.txt"), atomically: false, encoding: .utf8)
        var seen = Set<String>()
        var full = false
        let deadline = Date().addingTimeInterval(6)
        while Date() < deadline, !seen.contains(where: { $0.hasSuffix("/proj/a.jsonl") }), !full {
            if got.wait(1) { for item in got.all { if let i = item { seen.formUnion(i) } else { full = true } } }
        }
        #expect(seen.contains { $0.hasSuffix("/proj/a.jsonl") } || full)
        #expect(!seen.contains { $0.hasSuffix(".txt") })
    }

    @Test func picksUpAFolderThatAppearsLater() throws {
        let base = temp()
        defer { try? FileManager.default.removeItem(at: base) }
        let root = base.appendingPathComponent("later/deeper/projects")
        let got = Collector<Set<String>?>()
        let w = LogWatcher(roots: [root.path], latency: 0.2) { got.add($0) }
        w.start()
        defer { w.stop() }
        Thread.sleep(forTimeInterval: 0.3)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        // The folder appearing asks for a full scan.
        #expect(got.wait(5))
        #expect(got.all.contains { $0 == nil })
        Thread.sleep(forTimeInterval: 0.6)
        let before = got.all.count
        try "x\n".write(to: root.appendingPathComponent("s.jsonl"), atomically: false, encoding: .utf8)
        var found = false
        let deadline = Date().addingTimeInterval(6)
        while Date() < deadline, !found {
            _ = got.wait(1)
            found = got.all.dropFirst(before).contains { $0 == nil || $0!.contains { $0.hasSuffix("/s.jsonl") } }
        }
        #expect(found)
    }

    @Test func firesAtOnceThenAtMostOncePerLatency() throws {
        let root = temp()
        defer { try? FileManager.default.removeItem(at: root) }
        let times = Collector<Date>()
        let w = LogWatcher(roots: [root.path], latency: 1.0) { _ in times.add(Date()) }
        w.start()
        defer { w.stop() }
        Thread.sleep(forTimeInterval: 0.3)
        let f = root.appendingPathComponent("a.jsonl")
        let t0 = Date()
        try "0\n".write(to: f, atomically: false, encoding: .utf8)
        #expect(times.wait(3))
        #expect(times.all[0].timeIntervalSince(t0) < 0.8)
        // A burst right after: held back until a latency has passed since the first.
        let h = try FileHandle(forWritingTo: f)
        for i in 0..<10 {
            h.seekToEndOfFile()
            h.write(Data("\(i)\n".utf8))
            Thread.sleep(forTimeInterval: 0.05)
        }
        try h.close()
        #expect(times.wait(4))
        Thread.sleep(forTimeInterval: 1.5)
        let all = times.all
        #expect(all.count >= 2 && all.count <= 3)
        #expect(all[1].timeIntervalSince(all[0]) >= 0.9)
    }

    @Test func stopSilencesIt() throws {
        let root = temp()
        defer { try? FileManager.default.removeItem(at: root) }
        let got = Collector<Set<String>?>()
        let w = LogWatcher(roots: [root.path], latency: 0.2) { got.add($0) }
        w.start()
        Thread.sleep(forTimeInterval: 0.3)
        w.stop()
        try "x\n".write(to: root.appendingPathComponent("a.jsonl"), atomically: false, encoding: .utf8)
        #expect(!got.wait(1.0))
    }
}
