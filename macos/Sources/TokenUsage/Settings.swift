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

    var symbol: String { CurrencyOption.symbol(currency) }
    var rate: Double { currency == "USD" ? 1 : (fx[currency] ?? 1) }

    // MARK: persistence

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
            s = saved
            // Pick up catalog models added in newer versions.
            for m in Catalog.models where !s.models.contains(where: { $0.id == m.id }) {
                s.models.append(m)
            }
        }
        return s
    }

    func save() {
        if let data = try? JSONEncoder().encode(self) {
            Settings.defaults.set(data, forKey: Settings.key)
        }
    }
}
