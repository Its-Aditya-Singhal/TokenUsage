import Foundation
import Testing
@testable import TokenUsage

struct SettingsTests {
    /// Settings as 1.0 saved them: no alerts, hotkey, screen, welcomed or catalogVersion keys.
    static let v1JSON = """
    {"ringDisplay":"moneyAndPercent","mode":"live","period":"week","currency":"EUR",
     "fx":{"USD":1,"EUR":0.9,"GBP":0.75,"INR":90},"demoMultiplier":12,
     "models":[
       {"id":"claude-opus-5-5","name":"Claude Opus 5.5","icon":"asterisk","colorIndex":3,
        "rates":{"input":4,"cacheWrite5m":5,"cacheWrite1h":8,"cacheRead":0.2,"output":20},"monthlyBudget":250,"visible":false},
       {"id":"claude-opus-5-6","name":"Claude Opus 5.6","icon":"cpu","colorIndex":2,
        "rates":{"input":0,"cacheWrite5m":0,"cacheWrite1h":0,"cacheRead":0,"output":0},"monthlyBudget":40,"visible":false},
       {"id":"claude-opus-4-1","name":"Claude Opus 4.1","icon":"cpu","colorIndex":5,
        "rates":{"input":0,"cacheWrite5m":0,"cacheWrite1h":0,"cacheRead":0,"output":0},"monthlyBudget":60},
       {"id":"my-model","name":"Mine","icon":"cpu","colorIndex":1,
        "rates":{"input":1,"cacheWrite5m":0,"cacheWrite1h":0,"cacheRead":0,"output":2},"monthlyBudget":7},
       {"id":"other-zero","name":"Other","icon":"cpu","colorIndex":6,
        "rates":{"input":0,"cacheWrite5m":0,"cacheWrite1h":0,"cacheRead":0,"output":0},"monthlyBudget":9}
     ],
     "demoModels":[{"id":"demo-gpt","name":"X","icon":"hexagon","colorIndex":0,
        "rates":{"input":1,"cacheWrite5m":1,"cacheWrite1h":1,"cacheRead":1,"output":1},"monthlyBudget":5}],
     "manualTokens":{"my-model":{"input":10,"cacheWrite5m":0,"cacheWrite1h":0,"cacheRead":0,"output":5}}}
    """

    @Test func oneDotZeroJSONLoadsWithNothingLost() throws {
        let s = try JSONDecoder().decode(Settings.self, from: Data(Self.v1JSON.utf8))
        #expect(s.catalogVersion == 1)
        #expect(s.ringDisplay == .moneyAndPercent && s.period == .week && s.currency == "EUR")
        #expect(s.fx["EUR"] == 0.9 && s.demoMultiplier == 12)
        #expect(s.models.count == 5)
        #expect(s.demoModels.count == 1 && s.demoModels[0].monthlyBudget == 5)
        #expect(s.manualTokens["my-model"]?.output == 5)
        #expect(s.alerts && s.hotkey && s.screen == .main && !s.welcomed)
    }

    @Test func upgradeFillsOnlyZeroRateModels() throws {
        let saved = try JSONDecoder().decode(Settings.self, from: Data(Self.v1JSON.utf8))
        let s = Settings.upgraded(saved)
        #expect(s.catalogVersion == Catalog.version)
        func m(_ id: String) -> ModelPricing { s.models.first { $0.id == id }! }
        // Hand-priced and catalog-priced models are untouched.
        #expect(m("claude-opus-5-5").monthlyBudget == 250 && !m("claude-opus-5-5").visible)
        #expect(m("my-model").rates == Rates(input: 1, cacheWrite5m: 0, cacheWrite1h: 0, cacheRead: 0, output: 2))
        #expect(m("my-model").name == "Mine")
        // A zero-rate model gets the catalog entry but keeps budget, visibility and colour.
        let o = m("claude-opus-5-6")
        #expect(o.rates == Rates(4, 5, 8, 0.20, 20) && o.name == Catalog.known("claude-opus-5-6")!.name && o.icon == "asterisk")
        #expect(o.monthlyBudget == 40 && !o.visible && o.colorIndex == 2)
        // Legacy ids too.
        #expect(m("claude-opus-4-1").rates == Rates(15, 18.75, 30, 1.50, 75) && m("claude-opus-4-1").monthlyBudget == 60)
        // Unknown ids with zero rates stay as they are.
        #expect(m("other-zero").rates.isZero)
        // Catalog entries added later are appended.
        #expect(s.models.contains { $0.id == "claude-sonnet-5-6" })
        // Idempotent.
        #expect(Settings.upgraded(s) == s)
    }

    @Test func upgradeDoesNothingToCurrentSettings() {
        var s = Settings()
        s.models[0].rates = .zero
        s.models[0].name = "Edited"
        #expect(Settings.upgraded(s).models[0].name == "Edited")
    }

    @Test func roundTripKeepsEverything() throws {
        var s = Settings()
        s.alerts = false
        s.screen = .pointer
        s.welcomed = true
        let back = try JSONDecoder().decode(Settings.self, from: JSONEncoder().encode(s))
        #expect(back == s)
    }

    @Test func oneBadModelDoesNotDropTheList() throws {
        let json = """
        {"models":[{"id":"ok","name":"Ok","icon":"cpu","colorIndex":1,"rates":{"input":1,"cacheWrite5m":0,"cacheWrite1h":0,"cacheRead":0,"output":1},"monthlyBudget":1},{"id":"broken"}]}
        """
        let s = try JSONDecoder().decode(Settings.self, from: Data(json.utf8))
        #expect(s.models.map(\.id) == ["ok"])
    }

    @Test func catalogEntries() {
        let o = Catalog.known("claude-opus-5-6")!
        #expect(o.colorIndex == 4 && o.rates == Rates(4, 5, 8, 0.20, 20))
        let s = Catalog.known("claude-sonnet-5-6")!
        #expect(s.colorIndex == 6 && s.rates == Rates(2, 2.5, 4, 0.10, 10))
        #expect(Catalog.known("claude-fable-5")!.rates == Rates(10, 12.5, 20, 1, 50))
        #expect(Catalog.known("claude-fable-5-1")!.rates.cacheRead == 0.25)
        #expect(Catalog.known("claude-sonnet-4")!.rates == Rates(3, 3.75, 6, 0.30, 15))
        #expect(Catalog.known("nope") == nil)
        #expect(!Catalog.models.contains { $0.id == "claude-opus-4-7" })
        #expect(Catalog.legacy.count == 10)
        #expect(Set(Catalog.legacy.map(\.id)).isDisjoint(with: Catalog.models.map(\.id)))
        #expect(Catalog.unknown("claude-opus-4-7", colorIndex: 3).rates.input == 5)
        #expect(Catalog.unknown("claude-opus-4-7", colorIndex: 3).colorIndex == 3)
        #expect(Catalog.unknown("something-else", colorIndex: 1).rates.isZero)
        #expect(Catalog.normalize("claude-opus-4-1-20250805") == "claude-opus-4-1")
    }
}
