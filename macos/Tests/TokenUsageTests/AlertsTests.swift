import Foundation
import Testing
@testable import TokenUsage

struct AlertsTests {
    let cal = Fixture.calendar()
    let now = Fixture.date(2026, 6, 10, 15)

    @Test func firstCallIsSilent() {
        var st: AlertState?
        #expect(Alerts.update(&st, rows: [Fixture.row("a", spent: 95, budget: 100)], period: .today, now: now, calendar: cal) == nil)
        #expect(st?.levels["a"] == 80)
        // Still 80%: nothing new.
        #expect(Alerts.update(&st, rows: [Fixture.row("a", spent: 96, budget: 100)], period: .today, now: now, calendar: cal) == nil)
    }

    @Test func crossingsAnnounceOnce() {
        var st: AlertState?
        _ = Alerts.update(&st, rows: [Fixture.row("a", spent: 10, budget: 100)], period: .today, now: now, calendar: cal)
        let a80 = Alerts.update(&st, rows: [Fixture.row("a", spent: 81, budget: 100)], period: .today, now: now, calendar: cal)
        #expect(a80?.level == 80 && a80?.id == "a")
        #expect(Alerts.update(&st, rows: [Fixture.row("a", spent: 85, budget: 100)], period: .today, now: now, calendar: cal) == nil)
        let a100 = Alerts.update(&st, rows: [Fixture.row("a", spent: 120, budget: 100)], period: .today, now: now, calendar: cal)
        #expect(a100?.level == 100)
        #expect(Alerts.update(&st, rows: [Fixture.row("a", spent: 130, budget: 100)], period: .today, now: now, calendar: cal) == nil)
    }

    @Test func rearmsBelowSeventyPercent() {
        var st: AlertState?
        _ = Alerts.update(&st, rows: [Fixture.row("a", spent: 10, budget: 100)], period: .today, now: now, calendar: cal)
        _ = Alerts.update(&st, rows: [Fixture.row("a", spent: 85, budget: 100)], period: .today, now: now, calendar: cal)
        // 75% is not low enough to re-arm.
        _ = Alerts.update(&st, rows: [Fixture.row("a", spent: 75, budget: 100)], period: .today, now: now, calendar: cal)
        #expect(Alerts.update(&st, rows: [Fixture.row("a", spent: 82, budget: 100)], period: .today, now: now, calendar: cal) == nil)
        _ = Alerts.update(&st, rows: [Fixture.row("a", spent: 60, budget: 100)], period: .today, now: now, calendar: cal)
        #expect(st?.levels["a"] == nil)
        #expect(Alerts.update(&st, rows: [Fixture.row("a", spent: 82, budget: 100)], period: .today, now: now, calendar: cal)?.level == 80)
    }

    @Test func newDayClearsLevelsAndAlertsAgain() {
        var st: AlertState?
        _ = Alerts.update(&st, rows: [Fixture.row("a", spent: 90, budget: 100)], period: .today, now: now, calendar: cal)
        let tomorrow = now.addingTimeInterval(86_400)
        let a = Alerts.update(&st, rows: [Fixture.row("a", spent: 90, budget: 100)], period: .today, now: tomorrow, calendar: cal)
        #expect(a?.level == 80)
        #expect(st?.day == cal.startOfDay(for: tomorrow))
    }

    @Test func otherPeriodRecordsSilently() {
        var st: AlertState?
        _ = Alerts.update(&st, rows: [Fixture.row("a", spent: 10, budget: 100)], period: .today, now: now, calendar: cal)
        #expect(Alerts.update(&st, rows: [Fixture.row("a", spent: 150, budget: 100)], period: .week, now: now, calendar: cal) == nil)
        #expect(st?.period == .week && st?.levels["a"] == 100)
    }

    @Test func severalAtOnceReturnTheMostSerious() {
        var st: AlertState?
        let calm = [Fixture.row("a", spent: 10, budget: 100), Fixture.row("b", spent: 10, budget: 100), Fixture.row("c", spent: 10, budget: 100)]
        _ = Alerts.update(&st, rows: calm, period: .today, now: now, calendar: cal)
        let hot = [Fixture.row("a", spent: 85, budget: 100), Fixture.row("b", spent: 130, budget: 100), Fixture.row("c", spent: 110, budget: 100)]
        let alert = Alerts.update(&st, rows: hot, period: .today, now: now, calendar: cal)
        #expect(alert?.id == "b" && alert?.level == 100)
        // All three were recorded, so none repeats.
        #expect(Alerts.update(&st, rows: hot, period: .today, now: now, calendar: cal) == nil)
        #expect(st?.levels == ["a": 80, "b": 100, "c": 100])
    }

    @Test func rowsWithoutBudgetOrRatesNeverAlert() {
        var st: AlertState?
        _ = Alerts.update(&st, rows: [], period: .today, now: now, calendar: cal)
        let rows = [Fixture.row("nobudget", spent: 50, budget: 0), Fixture.row("norates", spent: 500, budget: 100, rates: .zero)]
        #expect(Alerts.update(&st, rows: rows, period: .today, now: now, calendar: cal) == nil)
        #expect(st?.levels.isEmpty == true)
    }
}
