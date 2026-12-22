import Foundation
@testable import TokenUsage

enum Fixture {
    static func calendar(_ zone: String = "America/New_York") -> Calendar {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = TimeZone(identifier: zone)!
        c.firstWeekday = 2
        return c
    }

    static func date(_ y: Int, _ m: Int, _ d: Int, _ h: Int = 0, _ mi: Int = 0, cal: Calendar = calendar()) -> Date {
        cal.date(from: DateComponents(year: y, month: m, day: d, hour: h, minute: mi))!
    }

    static func record(_ model: String = "claude-opus-5-5", at date: Date, input: Double = 1000, output: Double = 100,
                       cacheRead: Double = 0, write5m: Double = 0, project: String = "/Users/demo/code/web-app",
                       key: String = UUID().uuidString) -> UsageRecord {
        UsageRecord(key: key, date: date, model: model,
                    tokens: TokenBucket(input: input, cacheWrite5m: write5m, cacheRead: cacheRead, output: output),
                    project: project)
    }

    static func settings(_ period: Period) -> Settings {
        var s = Settings()
        s.period = period
        return s
    }

    /// What AppModel.usageByModel does, so totals can be compared with the rows.
    static func rowTotal(_ records: [UsageRecord], _ s: Settings, since start: Date) -> Double {
        let thresholds = Dictionary(s.models.map { ($0.id, $0.longThreshold) }, uniquingKeysWith: { a, _ in a })
        var out: [String: ModelUsage] = [:]
        for r in records where r.date >= start {
            var u = out[r.model] ?? ModelUsage()
            if let t = thresholds[r.model] ?? nil, r.tokens.prompt > t { u.long += r.tokens } else { u.standard += r.tokens }
            u.requests += 1
            out[r.model] = u
        }
        return s.models.filter(\.visible).reduce(0) { acc, m in acc + (out[m.id].map { m.cost($0) * s.rate } ?? 0) }
    }

    static func row(_ id: String, spent: Double, budget: Double, rates: Rates = Rates(1, 1, 1, 1, 1)) -> UsageRow {
        UsageRow(id: id, name: id.uppercased(), icon: "asterisk", colorIndex: 1,
                 usage: ModelUsage(standard: TokenBucket(input: 1_000_000, output: 100_000), requests: 10),
                 spent: spent, budget: budget, rates: rates, requests: 10)
    }
}

/// Thread-safe collector with a blocking wait, for callbacks from background queues.
final class Collector<T>: @unchecked Sendable {
    private let lock = NSLock()
    private var items: [T] = []
    private let sem = DispatchSemaphore(value: 0)
    func add(_ x: T) {
        lock.lock(); items.append(x); lock.unlock()
        sem.signal()
    }
    var all: [T] { lock.lock(); defer { lock.unlock() }; return items }
    /// Waits for one more item; false on timeout.
    func wait(_ seconds: TimeInterval = 5) -> Bool { sem.wait(timeout: .now() + seconds) == .success }
}
