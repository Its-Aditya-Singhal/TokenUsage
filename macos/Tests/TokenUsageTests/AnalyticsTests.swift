import Foundation
import Testing
@testable import TokenUsage

struct AnalyticsTests {
    let cal = Fixture.calendar()

    @Test func todaySlotsFollowDaylightSaving() {
        let s = Fixture.settings(.today)
        let spring = Analytics.insights(records: [], settings: s, now: Fixture.date(2026, 3, 8, 15), calendar: cal)
        #expect(spring.slots.count == 23)
        let fall = Analytics.insights(records: [], settings: s, now: Fixture.date(2026, 11, 1, 15), calendar: cal)
        #expect(fall.slots.count == 25)
        let plain = Analytics.insights(records: [], settings: s, now: Fixture.date(2026, 6, 10, 15), calendar: cal)
        #expect(plain.slots.count == 24)
        for ins in [spring, fall, plain] {
            for (a, b) in zip(ins.slots, ins.slots.dropFirst()) { #expect(a.end == b.start) }
            #expect(ins.slots.first?.start == cal.startOfDay(for: ins.slots[0].start))
            #expect(ins.slots.last?.end == cal.date(byAdding: .day, value: 1, to: ins.slots[0].start))
        }
    }

    @Test func recordsLandInTheRightHourOnDstDays() {
        // 01:30 EST and 01:30 EDT on the fall-back day are different slots.
        let day = Fixture.date(2026, 11, 1)
        let first = day.addingTimeInterval(1.5 * 3600)
        let second = day.addingTimeInterval(2.5 * 3600)
        let recs = [Fixture.record(at: first), Fixture.record(at: second)]
        let ins = Analytics.insights(records: recs, settings: Fixture.settings(.today), now: day.addingTimeInterval(10 * 3600), calendar: cal)
        #expect(ins.slots[1].spent > 0)
        #expect(ins.slots[2].spent > 0)
        #expect(ins.slots[3].spent == 0)
        #expect(ins.requests == 2)
    }

    @Test func weekAndMonthSlotsAreCalendarDays() {
        let now = Fixture.date(2026, 3, 12, 9)
        let w = Analytics.insights(records: [], settings: Fixture.settings(.week), now: now, calendar: cal)
        #expect(w.slots.count == 7)
        #expect(w.slots[0].start == Fixture.date(2026, 3, 6))
        #expect(w.slots[6].start == Fixture.date(2026, 3, 12))
        // The week spans the spring-forward day, which is 23 hours long.
        #expect(w.slots[2].end.timeIntervalSince(w.slots[2].start) == 23 * 3600)
        let m = Analytics.insights(records: [], settings: Fixture.settings(.month), now: now, calendar: cal)
        #expect(m.slots.count == 30)
        #expect(m.slots[29].start == Fixture.date(2026, 3, 12))
    }

    @Test func totalsEqualRows() {
        let now = Fixture.date(2026, 6, 10, 15)
        var s = Fixture.settings(.week)
        s.models = s.models.map { m in
            var m = m
            if m.id == "claude-haiku-5-5" { m.visible = false }
            return m
        }
        var recs: [UsageRecord] = []
        for i in 0..<300 {
            let model = ["claude-opus-5-5", "claude-haiku-5-5", "gpt-6.3-astra", "claude-sonnet-5-5", "mystery-model"][i % 5]
            recs.append(Fixture.record(model, at: now.addingTimeInterval(-Double(i) * 1700), input: Double(i % 7) * 60_000 + 500,
                                       output: 700, cacheRead: Double(i % 3) * 10_000, write5m: 1000))
        }
        // One request past the long-context threshold of gpt-6.3-astra.
        recs.append(Fixture.record("gpt-6.3-astra", at: now.addingTimeInterval(-60), input: 300_000, output: 1000))
        let ins = Analytics.insights(records: recs, settings: s, now: now, calendar: cal)
        let start = cal.date(byAdding: .day, value: -6, to: cal.startOfDay(for: now))!
        let expectedOurs = Fixture.rowTotal(recs, s, since: start)
        #expect(abs(ins.spent - expectedOurs) < 1e-9)
        #expect(abs(ins.slots.reduce(0) { $0 + $1.spent } - ins.spent) < 1e-9)
        #expect(abs(ins.projects.reduce(0) { $0 + $1.spent } - ins.spent) < 1e-9)
        #expect(ins.projects.reduce(0) { $0 + $1.requests } == ins.requests)
    }

    @Test func hiddenAndUnknownModelsDoNotCount() {
        let now = Fixture.date(2026, 6, 10, 15)
        var s = Fixture.settings(.today)
        s.models[0].visible = false
        let hiddenID = s.models[0].id
        let recs = [Fixture.record(hiddenID, at: now.addingTimeInterval(-600)),
                    Fixture.record("not-in-settings", at: now.addingTimeInterval(-600)),
                    Fixture.record("claude-sonnet-5-5", at: now.addingTimeInterval(-600))]
        let ins = Analytics.insights(records: recs, settings: s, now: now, calendar: cal)
        #expect(ins.requests == 1)
        #expect(ins.lastActivity.keys.sorted() == ["claude-sonnet-5-5"])
        #expect(ins.slots.allSatisfy { $0.byModel[hiddenID] == nil })
    }

    @Test func previousForToday() {
        let now = Fixture.date(2026, 6, 10, 15)
        let y = Fixture.date(2026, 6, 9)
        let recs = [Fixture.record(at: now.addingTimeInterval(-3600)),
                    Fixture.record(at: y.addingTimeInterval(9 * 3600)),    // before 15:00 yesterday: counts
                    Fixture.record(at: y.addingTimeInterval(20 * 3600))]   // after: does not
        let ins = Analytics.insights(records: recs, settings: Fixture.settings(.today), now: now, calendar: cal)
        let one = Fixture.rowTotal([recs[1]], Fixture.settings(.today), since: .distantPast)
        #expect(abs((ins.previous ?? -1) - one) < 1e-12)
        let none = Analytics.insights(records: [recs[0]], settings: Fixture.settings(.today), now: now, calendar: cal)
        #expect(none.previous == nil)
    }

    @Test func previousForWeekAndMonth() {
        let now = Fixture.date(2026, 6, 10, 15)
        let recs = [Fixture.record(at: now.addingTimeInterval(-3600)),
                    Fixture.record(at: now.addingTimeInterval(-9 * 86_400)),
                    Fixture.record(at: now.addingTimeInterval(-20 * 86_400))]
        let week = Analytics.insights(records: recs, settings: Fixture.settings(.week), now: now, calendar: cal)
        let each = Fixture.rowTotal([recs[1]], Fixture.settings(.week), since: .distantPast)
        #expect(abs((week.previous ?? -1) - each) < 1e-12)
        let month = Analytics.insights(records: recs, settings: Fixture.settings(.month), now: now, calendar: cal)
        #expect(month.previous == nil)
        let fresh = Analytics.insights(records: [recs[0]], settings: Fixture.settings(.week), now: now, calendar: cal)
        #expect(fresh.previous == nil)
    }

    @Test func forecastForToday() {
        let now = Fixture.date(2026, 6, 10, 12)
        let cost = Fixture.rowTotal([Fixture.record(at: now)], Fixture.settings(.today), since: .distantPast)
        var recs = [Fixture.record(at: now.addingTimeInterval(-600))]
        // Two active days before today: each has one request before noon and one after.
        for d in [1, 3] {
            let day = cal.date(byAdding: .day, value: -d, to: cal.startOfDay(for: now))!
            recs.append(Fixture.record(at: day.addingTimeInterval(9 * 3600)))
            recs.append(Fixture.record(at: day.addingTimeInterval(15 * 3600)))
        }
        let ins = Analytics.insights(records: recs, settings: Fixture.settings(.today), now: now, calendar: cal)
        #expect(ins.forecast?.kind == .endOfDay)
        #expect(abs((ins.forecast?.value ?? 0) - 2 * cost) < 1e-12)
        #expect(abs((ins.forecastByModel["claude-opus-5-5"] ?? 0) - 2 * cost) < 1e-12)
        // No active day before today: no forecast.
        let lone = Analytics.insights(records: [recs[0]], settings: Fixture.settings(.today), now: now, calendar: cal)
        #expect(lone.forecast == nil)
        let empty = Analytics.insights(records: [], settings: Fixture.settings(.today), now: now, calendar: cal)
        #expect(empty.forecast == nil)
    }

    @Test func forecastForWeekAndMonthCountsFromFirstActiveDay() {
        let now = Fixture.date(2026, 6, 10, 15)
        let c = Fixture.rowTotal([Fixture.record(at: now)], Fixture.settings(.week), since: .distantPast)
        // First activity 2 days ago: elapsed = 3 days (that day, yesterday, today).
        let recs = [Fixture.record(at: now.addingTimeInterval(-2 * 86_400)), Fixture.record(at: now.addingTimeInterval(-600))]
        let w = Analytics.insights(records: recs, settings: Fixture.settings(.week), now: now, calendar: cal)
        #expect(w.forecast?.kind == .per30Days)
        #expect(abs((w.forecast?.value ?? 0) - 2 * c / 3 * 30) < 1e-12)
        let m = Analytics.insights(records: recs, settings: Fixture.settings(.month), now: now, calendar: cal)
        #expect(m.forecast?.kind == .perDay)
        #expect(abs((m.forecast?.value ?? 0) - 2 * c / 3) < 1e-12)
        #expect(abs((m.forecastByModel["claude-opus-5-5"] ?? 0) - 2 * c / 3) < 1e-12)
    }

    @Test func lastHourIgnoresThePeriod() {
        let now = Fixture.date(2026, 6, 10, 15)
        let recs = [Fixture.record(at: now.addingTimeInterval(-1800)), Fixture.record(at: now.addingTimeInterval(-7200))]
        let ins = Analytics.insights(records: recs, settings: Fixture.settings(.month), now: now, calendar: cal)
        let one = Fixture.rowTotal([recs[0]], Fixture.settings(.month), since: .distantPast)
        #expect(abs(ins.lastHour - one) < 1e-12)
    }

    @Test func cacheMaths() {
        let now = Fixture.date(2026, 6, 10, 15)
        // claude-opus-5-5: input 4, cache read 0.20 per MTok. 1M read tokens + 1M fresh input.
        let r = Fixture.record(at: now, input: 1_000_000, output: 0, cacheRead: 1_000_000)
        let ins = Analytics.insights(records: [r], settings: Fixture.settings(.today), now: now, calendar: cal)
        #expect(abs(ins.cacheSaved - (2 * 4 - (4 + 0.2))) < 1e-9)
        #expect(abs(ins.cacheHitRate - 0.5) < 1e-12)
        // Writing to the cache costs more than plain input: never negative.
        let w = Fixture.record(at: now, input: 0, output: 0, write5m: 1_000_000)
        let neg = Analytics.insights(records: [w], settings: Fixture.settings(.today), now: now, calendar: cal)
        #expect(neg.cacheSaved == 0)
        #expect(neg.cacheHitRate == 0)
    }

    @Test func projectNames() {
        let home = "/Users/demo"
        #expect(Analytics.projectName("/Users/demo/code/web-app", home: home) == "web-app")
        #expect(Analytics.projectName("/Users/demo", home: home) == "Home")
        #expect(Analytics.projectName("/Users/demo/", home: home) == "Home")
        #expect(Analytics.projectName("", home: home) == "Unknown")
        for t in ["/tmp", "/tmp/x", "/private/tmp/x", "/private/var/folders/ab/cd/T/x", "/var/folders/ab/T"] {
            #expect(Analytics.projectName(t, home: home) == "Temporary")
            #expect(Analytics.projectID(t) == Analytics.tempID)
        }
        #expect(Analytics.projectName("/tmpfoo/x", home: home) == "x")
    }

    @Test func projectsCollapseAndDisambiguate() {
        let now = Fixture.date(2026, 6, 10, 15)
        let paths = ["/Users/demo/a/app", "/Users/demo/b/app", "/tmp/one", "/private/var/folders/x/T/two", "", "/Users/demo/solo"]
        let recs = paths.enumerated().map { i, p in
            Fixture.record(at: now.addingTimeInterval(-Double(i) * 60), input: Double(1000 * (i + 1)), project: p)
        }
        let ins = Analytics.insights(records: recs, settings: Fixture.settings(.today), now: now, calendar: cal, home: "/Users/demo")
        let names = Set(ins.projects.map(\.name))
        #expect(names == ["a/app", "b/app", "Temporary", "Unknown", "solo"])
        #expect(ins.projects.first { $0.name == "Temporary" }?.requests == 2)
        #expect(zip(ins.projects, ins.projects.dropFirst()).allSatisfy { $0.spent >= $1.spent })
    }

    @Test func longContextRatesApplyPerRequest() {
        let now = Fixture.date(2026, 6, 10, 15)
        let s = Fixture.settings(.today)
        let small = Fixture.record("claude-haiku-5-5", at: now, input: 99_000, output: 0)
        let big = Fixture.record("claude-haiku-5-5", at: now, input: 101_000, output: 0)
        let ins = Analytics.insights(records: [small, big], settings: s, now: now, calendar: cal)
        // 99k at 0.10 and 101k at 0.50 per MTok.
        #expect(abs(ins.spent - (99_000 * 0.10 + 101_000 * 0.50) / 1e6) < 1e-12)
    }

    // MARK: spread and flat

    @Test func spreadIsDeterministicAndAddsUp() {
        let rows = [Fixture.row("a", spent: 12.5, budget: 30), Fixture.row("b", spent: 3.25, budget: 30)]
        for period in Period.allCases {
            let now = Fixture.date(2026, 6, 10, 15, 20)
            let x = Analytics.spread(rows: rows, period: period, now: now, calendar: cal)
            let y = Analytics.spread(rows: rows, period: period, now: now, calendar: cal)
            #expect(x == y)
            #expect(x.hasHistory)
            #expect(abs(x.spent - 15.75) < 1e-9)
            #expect(abs(x.slots.reduce(0) { $0 + $1.spent } - 15.75) < 1e-9)
            for row in rows { #expect(abs(x.slots.reduce(0) { $0 + ($1.byModel[row.id] ?? 0) } - row.spent) < 1e-9) }
            #expect(x.projects.count == 5)
            #expect(abs(x.projects.reduce(0) { $0 + $1.spent } - x.spent) < 1e-9)
            #expect(x.lastActivity["a"] == now)
            #expect(x.forecast != nil)
            #expect(x.cacheHitRate > 0 && x.cacheSaved > 0)
            #expect(x.slots.allSatisfy { $0.start > now ? $0.spent == 0 : true })
        }
        let today = Analytics.spread(rows: rows, period: .today, now: Fixture.date(2026, 6, 10, 15, 20), calendar: cal)
        #expect(today.slots.count == 24)
        let night = today.slots[3].spent, morning = today.slots[10].spent
        #expect(morning > night * 3)
        #expect(Analytics.spread(rows: rows, period: .month, now: Fixture.date(2026, 6, 10), calendar: cal).previous == nil)
    }

    @Test func flatHasNoHistory() {
        let rows = [Fixture.row("a", spent: 2, budget: 10), Fixture.row("b", spent: 3, budget: 5)]
        let f = Analytics.flat(rows: rows, period: .week)
        #expect(!f.hasHistory)
        #expect(f.spent == 5 && f.budget == 15 && f.requests == 20)
        #expect(f.slots.isEmpty && f.forecast == nil && f.previous == nil)
    }
}
