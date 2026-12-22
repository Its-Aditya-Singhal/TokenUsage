import Foundation

enum RingDisplay: String, Codable, CaseIterable, Sendable {
    case percent, moneyAndPercent, tokens
}

enum DataMode: String, Codable, CaseIterable, Sendable {
    case demo, manual, live
    var title: String {
        switch self {
        case .demo: return "Demo"
        case .manual: return "Manual"
        case .live: return "Live feed"
        }
    }
}

enum Period: String, Codable, CaseIterable, Sendable {
    case today, week, month
    var title: String {
        switch self {
        case .today: return "Today"
        case .week: return "Last 7 days"
        case .month: return "Last 30 days"
        }
    }
    var days: Int {
        switch self {
        case .today: return 1
        case .week: return 7
        case .month: return 30
        }
    }
    func start(now: Date = Date()) -> Date {
        let cal = Calendar.current
        let sod = cal.startOfDay(for: now)
        return cal.date(byAdding: .day, value: -(days - 1), to: sod) ?? sod
    }
}

struct CurrencyOption: Sendable {
    let code: String
    let symbol: String
    static let all: [CurrencyOption] = [
        CurrencyOption(code: "USD", symbol: "$"),
        CurrencyOption(code: "EUR", symbol: "€"),
        CurrencyOption(code: "GBP", symbol: "£"),
        CurrencyOption(code: "INR", symbol: "₹"),
    ]
    static func symbol(_ code: String) -> String { all.first { $0.code == code }?.symbol ?? "$" }
}

/// Which screen the widget lives on.
enum ScreenChoice: String, Codable, CaseIterable, Sendable {
    case main, pointer
    var title: String {
        switch self {
        case .main: return "Main"
        case .pointer: return "Follow pointer"
        }
    }
}

/// One bad array element must not discard the whole saved list.
private struct Lossy<T: Decodable>: Decodable {
    let value: T?
    init(from decoder: Decoder) throws { value = try? T(from: decoder) }
}

struct Settings: Codable, Equatable, Sendable {
    var ringDisplay: RingDisplay = .percent
    var mode: DataMode = .live
    var period: Period = .today
    var currency: String = "USD"
    /// 1 USD = fx[code] units. Rough defaults; edit under Token costs.
    var fx: [String: Double] = ["USD": 1, "EUR": 0.85, "GBP": 0.75, "INR": 90]
    var demoMultiplier: Double = 10
    var models: [ModelPricing] = Catalog.models
    var demoModels: [ModelPricing] = Catalog.demoModels
    var manualTokens: [String: TokenBucket] = [:]
    /// Slide a card out of the tab when a model passes 80% and 100% of its budget.
    var alerts: Bool = true
    /// Global shortcut ⌃⌥⌘T.
    var hotkey: Bool = true
    var screen: ScreenChoice = .main
    /// The first-run hint was shown.
    var welcomed: Bool = false
    /// Catalog.version the saved models were last brought up to.
    var catalogVersion: Int = Catalog.version

    var symbol: String { CurrencyOption.symbol(currency) }
    var rate: Double { currency == "USD" ? 1 : (fx[currency] ?? 1) }

    // MARK: persistence

    init() {}

    /// Every field is optional on disk, so settings saved by an older version keep loading.
    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        let d = Settings()
        ringDisplay = (try? c.decodeIfPresent(RingDisplay.self, forKey: .ringDisplay)) ?? d.ringDisplay
        mode = (try? c.decodeIfPresent(DataMode.self, forKey: .mode)) ?? d.mode
        period = (try? c.decodeIfPresent(Period.self, forKey: .period)) ?? d.period
        currency = (try? c.decodeIfPresent(String.self, forKey: .currency)) ?? d.currency
        fx = (try? c.decodeIfPresent([String: Double].self, forKey: .fx)) ?? d.fx
        demoMultiplier = (try? c.decodeIfPresent(Double.self, forKey: .demoMultiplier)) ?? d.demoMultiplier
        models = (try? c.decodeIfPresent([Lossy<ModelPricing>].self, forKey: .models))?.compactMap(\.value) ?? d.models
        demoModels = (try? c.decodeIfPresent([Lossy<ModelPricing>].self, forKey: .demoModels))?.compactMap(\.value) ?? d.demoModels
        manualTokens = (try? c.decodeIfPresent([String: TokenBucket].self, forKey: .manualTokens)) ?? d.manualTokens
        alerts = (try? c.decodeIfPresent(Bool.self, forKey: .alerts)) ?? d.alerts
        hotkey = (try? c.decodeIfPresent(Bool.self, forKey: .hotkey)) ?? d.hotkey
        screen = (try? c.decodeIfPresent(ScreenChoice.self, forKey: .screen)) ?? d.screen
        welcomed = (try? c.decodeIfPresent(Bool.self, forKey: .welcomed)) ?? d.welcomed
        // Absent in 1.0, which is catalog version 1.
        catalogVersion = (try? c.decodeIfPresent(Int.self, forKey: .catalogVersion)) ?? 1
    }

    private static let key = "settings.v1"

    /// Snapshot runs (TOKENUSAGE_SNAPSHOT) use a throwaway store so they never touch real settings.
    private static let defaults: UserDefaults = {
        let suite = "app.tokenusage.snapshot"
        if ProcessInfo.processInfo.environment["TOKENUSAGE_SNAPSHOT"] != nil, let d = UserDefaults(suiteName: suite) {
            d.removePersistentDomain(forName: suite)
            return d
        }
        return .standard
    }()

    static func load() -> Settings {
        var s = Settings()
        if let data = defaults.data(forKey: key),
           let saved = try? JSONDecoder().decode(Settings.self, from: data) {
            s = upgraded(saved)
            if s != saved { s.save() }
        }
        return s
    }

    /// Brings settings saved by an older version up to the current catalog. Pure, so tests can call it.
    /// Models the user priced by hand are never touched.
    static func upgraded(_ saved: Settings) -> Settings {
        var s = saved
        if s.catalogVersion < Catalog.version {
            for i in s.models.indices where s.models[i].rates.isZero {
                guard let k = Catalog.known(s.models[i].id) else { continue }
                s.models[i].name = k.name
                s.models[i].icon = k.icon
                s.models[i].rates = k.rates
                s.models[i].longThreshold = k.longThreshold
                s.models[i].longRates = k.longRates
            }
            s.catalogVersion = Catalog.version
        }
        // Pick up catalog models added in newer versions.
        for m in Catalog.models where !s.models.contains(where: { $0.id == m.id }) {
            s.models.append(m)
        }
        return s
    }

    func save() {
        if let data = try? JSONEncoder().encode(self) {
            Settings.defaults.set(data, forKey: Settings.key)
        }
    }
}
