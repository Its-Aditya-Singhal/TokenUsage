import Foundation

struct BudgetAlert: Identifiable, Equatable, Sendable {
    /// Model id.
    let id: String
    let name: String
    let icon: String
    let colorIndex: Int
    /// 80 or 100 (percent of budget).
    let level: Int
    let fraction: Double
}

/// Which alerts were already shown. Persisted by the caller.
struct AlertState: Codable, Equatable, Sendable {
    var period: Period
    /// Start of the day the state belongs to.
    var day: Date
    /// Highest level already announced per model id.
    var levels: [String: Int] = [:]
}

enum Alerts {
    /// A model below this share of its budget is armed again.
    static let rearm = 0.7

    static func level(_ fraction: Double) -> Int {
        fraction >= 1 ? 100 : (fraction >= 0.8 ? 80 : 0)
    }

    /// Returns the most serious newly crossed level, if any, and records it.
    /// The first call, or one for another period, only records where things stand.
    static func update(_ state: inout AlertState?, rows: [UsageRow], period: Period, now: Date = Date(),
                       calendar: Calendar = .current) -> BudgetAlert? {
        let day = calendar.startOfDay(for: now)
        let eligible = rows.filter { $0.budget > 0 && $0.hasRates }

        guard var s = state, s.period == period else {
            var fresh = AlertState(period: period, day: day)
            for r in eligible where level(r.fraction) > 0 { fresh.levels[r.id] = level(r.fraction) }
            state = fresh
            return nil
        }
        if s.day != day {
            if period == .today { s.levels = [:] }
            s.day = day
        }

        var best: BudgetAlert?
        for r in eligible {
            let f = r.fraction
            if f < rearm {
                s.levels[r.id] = nil
                continue
            }
            let lv = level(f)
            guard lv > (s.levels[r.id] ?? 0) else { continue }
            s.levels[r.id] = lv
            let a = BudgetAlert(id: r.id, name: r.name, icon: r.icon, colorIndex: r.colorIndex, level: lv, fraction: f)
            if let b = best, (b.level, b.fraction) >= (a.level, a.fraction) { continue }
            best = a
        }
        state = s
        return best
    }
}
