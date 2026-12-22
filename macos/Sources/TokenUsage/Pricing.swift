import Foundation

/// Prices in USD per million tokens.
struct Rates: Codable, Equatable, Sendable {
    var input: Double
    var cacheWrite5m: Double
    var cacheWrite1h: Double
    var cacheRead: Double
    var output: Double

    static let zero = Rates(input: 0, cacheWrite5m: 0, cacheWrite1h: 0, cacheRead: 0, output: 0)

    init(input: Double, cacheWrite5m: Double, cacheWrite1h: Double, cacheRead: Double, output: Double) {
        self.input = input
        self.cacheWrite5m = cacheWrite5m
        self.cacheWrite1h = cacheWrite1h
        self.cacheRead = cacheRead
        self.output = output
    }

    init(_ input: Double, _ w5: Double, _ w1: Double, _ read: Double, _ output: Double) {
        self.init(input: input, cacheWrite5m: w5, cacheWrite1h: w1, cacheRead: read, output: output)
    }

    func scaled(_ k: Double) -> Rates {
        Rates(input * k, cacheWrite5m * k, cacheWrite1h * k, cacheRead * k, output * k)
    }

    var isZero: Bool { input == 0 && cacheWrite5m == 0 && cacheWrite1h == 0 && cacheRead == 0 && output == 0 }
}

struct TokenBucket: Codable, Equatable, Sendable {
    var input: Double = 0
    var cacheWrite5m: Double = 0
    var cacheWrite1h: Double = 0
    var cacheRead: Double = 0
    var output: Double = 0

    var cacheWrite: Double { cacheWrite5m + cacheWrite1h }
    var prompt: Double { input + cacheWrite5m + cacheWrite1h + cacheRead }
    var total: Double { prompt + output }

    static func += (l: inout TokenBucket, r: TokenBucket) {
        l.input += r.input
        l.cacheWrite5m += r.cacheWrite5m
        l.cacheWrite1h += r.cacheWrite1h
        l.cacheRead += r.cacheRead
        l.output += r.output
    }

    static func + (l: TokenBucket, r: TokenBucket) -> TokenBucket {
        var x = l
        x += r
        return x
    }

    func scaled(_ k: Double) -> TokenBucket {
        TokenBucket(input: input * k, cacheWrite5m: cacheWrite5m * k, cacheWrite1h: cacheWrite1h * k,
                    cacheRead: cacheRead * k, output: output * k)
    }

    /// Cost in USD.
    func cost(_ r: Rates) -> Double {
        (input * r.input + cacheWrite5m * r.cacheWrite5m + cacheWrite1h * r.cacheWrite1h
            + cacheRead * r.cacheRead + output * r.output) / 1_000_000
    }
}

/// Usage of one model, split by whether a request crossed the model's long-context threshold.
struct ModelUsage: Equatable, Sendable {
    var standard = TokenBucket()
    var long = TokenBucket()
    var requests = 0
    var total: TokenBucket { standard + long }
}

struct ModelPricing: Codable, Equatable, Identifiable, Sendable {
    var id: String
    var name: String
    var icon: String
    var colorIndex: Int
    var rates: Rates
    /// Prompt size (tokens) above which `longRates` apply to the whole request.
    var longThreshold: Double?
    var longRates: Rates?
    /// Budget per 30 days, in USD (demo models: in display currency).
    var monthlyBudget: Double
    var visible: Bool = true

    init(id: String, name: String, icon: String, colorIndex: Int, rates: Rates, longThreshold: Double? = nil,
         longRates: Rates? = nil, monthlyBudget: Double, visible: Bool = true) {
        self.id = id
        self.name = name
        self.icon = icon
        self.colorIndex = colorIndex
        self.rates = rates
        self.longThreshold = longThreshold
        self.longRates = longRates
        self.monthlyBudget = monthlyBudget
        self.visible = visible
    }

    /// `visible` may be missing in settings saved by older versions.
    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(String.self, forKey: .id)
        name = try c.decode(String.self, forKey: .name)
        icon = try c.decode(String.self, forKey: .icon)
        colorIndex = try c.decode(Int.self, forKey: .colorIndex)
        rates = try c.decode(Rates.self, forKey: .rates)
        longThreshold = try c.decodeIfPresent(Double.self, forKey: .longThreshold)
        longRates = try c.decodeIfPresent(Rates.self, forKey: .longRates)
        monthlyBudget = try c.decode(Double.self, forKey: .monthlyBudget)
        visible = try c.decodeIfPresent(Bool.self, forKey: .visible) ?? true
    }

    func cost(_ u: ModelUsage, multiplier: Double = 1) -> Double {
        u.standard.cost(rates.scaled(multiplier)) + u.long.cost((longRates ?? rates).scaled(multiplier))
    }
}

enum Catalog {
    /// Raise when prices or names below change, so saved zero-rate entries get filled in once.
    static let version = 3

    static let gptRates = Rates(8, 8, 8, 0.40, 40)
    static let gptLong = Rates(16, 16, 16, 0.80, 60)
    static let opus5Rates = Rates(5, 6.25, 10, 0.50, 25)

    /// List API prices (USD / MTok). Claude: platform.claude.com pricing page.
    /// GPT: third-party published rates for GPT-6.x Astra (edit in Settings if they change).
    static let models: [ModelPricing] = [
        ModelPricing(id: "claude-opus-5-6", name: "Claude Opus 5.6", icon: "asterisk", colorIndex: 4,
                     rates: Rates(4, 5, 8, 0.20, 20), monthlyBudget: 100),
        ModelPricing(id: "claude-sonnet-5-6", name: "Claude Sonnet 5.6", icon: "asterisk", colorIndex: 6,
                     rates: Rates(2, 2.5, 4, 0.10, 10), monthlyBudget: 100),
        ModelPricing(id: "claude-opus-5-5", name: "Claude Opus 5.5", icon: "asterisk", colorIndex: 3,
                     rates: Rates(4, 5, 8, 0.20, 20), monthlyBudget: 100),
        ModelPricing(id: "claude-sonnet-5-5", name: "Claude Sonnet 5.5", icon: "asterisk", colorIndex: 1,
                     rates: Rates(2, 2.5, 4, 0.10, 10), monthlyBudget: 100),
        ModelPricing(id: "claude-fable-5-2", name: "Claude Fable 5.2", icon: "asterisk", colorIndex: 7,
                     rates: Rates(8, 10, 16, 0.20, 40), monthlyBudget: 100),
        ModelPricing(id: "claude-haiku-5-5", name: "Claude Haiku 5.5", icon: "asterisk", colorIndex: 2,
                     rates: Rates(0.10, 0.125, 0.20, 0.01, 0.50),
                     longThreshold: 100_000, longRates: Rates(0.50, 0.625, 1, 0.05, 2.50), monthlyBudget: 100),
        ModelPricing(id: "claude-opus-5", name: "Claude Opus 5", icon: "asterisk", colorIndex: 4,
                     rates: opus5Rates, monthlyBudget: 100),
        ModelPricing(id: "claude-opus-4-8", name: "Claude Opus 4.8", icon: "asterisk", colorIndex: 6,
                     rates: opus5Rates, monthlyBudget: 100),
        ModelPricing(id: "claude-sonnet-5", name: "Claude Sonnet 5", icon: "asterisk", colorIndex: 5,
                     rates: Rates(2, 2.5, 4, 0.20, 10), monthlyBudget: 100),
        ModelPricing(id: "claude-haiku-4-5", name: "Claude Haiku 4.5", icon: "asterisk", colorIndex: 2,
                     rates: Rates(1, 1.25, 2, 0.10, 5), monthlyBudget: 100),
        ModelPricing(id: "gpt-6.3-astra", name: "GPT-6.3 Astra", icon: "hexagon", colorIndex: 0,
                     rates: gptRates, longThreshold: 272_000, longRates: gptLong, monthlyBudget: 100),
        ModelPricing(id: "gpt-6.2-astra", name: "GPT-6.2 Astra", icon: "hexagon", colorIndex: 4,
                     rates: gptRates, longThreshold: 272_000, longRates: gptLong, monthlyBudget: 100),
        ModelPricing(id: "codex-auto-review", name: "Codex auto-review", icon: "hexagon", colorIndex: 6,
                     rates: gptRates, longThreshold: 272_000, longRates: gptLong, monthlyBudget: 100),
    ]

    /// Older models: not listed, but priced when they turn up in the logs.
    static let legacy: [ModelPricing] = {
        func m(_ id: String, _ r: Rates) -> ModelPricing {
            ModelPricing(id: id, name: prettyName(id), icon: "asterisk", colorIndex: 0, rates: r, monthlyBudget: 100)
        }
        let opus4 = Rates(5, 6.25, 10, 0.50, 25)
        let opus41 = Rates(15, 18.75, 30, 1.50, 75)
        let sonnet4 = Rates(3, 3.75, 6, 0.30, 15)
        let list = [
            m("claude-fable-5-1", Rates(10, 12.50, 20, 0.25, 50)),
            m("claude-fable-5", Rates(10, 12.50, 20, 1, 50)),
            m("claude-opus-4-7", opus4), m("claude-opus-4-6", opus4), m("claude-opus-4-5", opus4),
            m("claude-opus-4-1", opus41), m("claude-opus-4", opus41),
            m("claude-sonnet-4-6", sonnet4), m("claude-sonnet-4-5", sonnet4), m("claude-sonnet-4", sonnet4),
        ]
        return list.filter { l in !models.contains { $0.id == l.id } }
    }()

    /// The catalog entry for a model id, or its legacy entry.
    static func known(_ id: String) -> ModelPricing? {
        models.first { $0.id == id } ?? legacy.first { $0.id == id }
    }

    /// Demo models from the original concept. Rates are "example rates", multiplied by the demo multiplier (10x).
    static let demoModels: [ModelPricing] = [
        ModelPricing(id: "demo-gpt", name: "GPT-6.3 Astra", icon: "hexagon", colorIndex: 0,
                     rates: Rates(0.25, 0.25, 0.25, 0.025, 2.0), monthlyBudget: 2.77 * 30),
        ModelPricing(id: "demo-claude", name: "Claude Sonnet 5.5", icon: "asterisk", colorIndex: 1,
                     rates: Rates(0.30, 0.375, 0.6, 0.03, 1.5), monthlyBudget: 3.33 * 30),
        ModelPricing(id: "demo-decider", name: "Decider v1.3", icon: "ladybug", colorIndex: 2,
                     rates: Rates(0.20, 0.25, 0.4, 0.02, 0.8), monthlyBudget: 4.99 * 30),
    ]

    /// Demo usage for "Today".
    static let demoTokens: [String: TokenBucket] = [
        "demo-gpt": TokenBucket(input: 120_000, output: 14_000),
        "demo-claude": TokenBucket(input: 438_000, output: 75_333),
        "demo-decider": TokenBucket(input: 700_000, output: 150_000),
    ]

    /// How much more usage the demo shows for longer periods, per demo model.
    static func demoFactor(_ index: Int, _ period: Period) -> Double {
        switch period {
        case .today: return 1
        case .week: return [6.2, 5.6, 7.9][index % 3]
        case .month: return [24, 21, 33][index % 3]
        }
    }

    static func normalize(_ id: String) -> String {
        // claude-haiku-4-5-20251001 -> claude-haiku-4-5
        if let r = id.range(of: #"-\d{8}$"#, options: .regularExpression) {
            return String(id[..<r.lowerBound])
        }
        return id
    }

    static func unknown(_ id: String, colorIndex: Int) -> ModelPricing {
        if var k = legacy.first(where: { $0.id == id }) {
            k.colorIndex = colorIndex
            return k
        }
        let icon = id.hasPrefix("claude") ? "asterisk" : (id.hasPrefix("gpt") || id.contains("codex") ? "hexagon" : "cpu")
        return ModelPricing(id: id, name: prettyName(id), icon: icon, colorIndex: colorIndex,
                            rates: .zero, monthlyBudget: 100)
    }

    static func prettyName(_ id: String) -> String {
        if id.hasPrefix("gpt-") {
            let parts = id.split(separator: "-")
            guard parts.count >= 2 else { return id.uppercased() }
            let rest = parts.dropFirst(2).map { $0.capitalized }.joined(separator: " ")
            return "GPT-\(parts[1])" + (rest.isEmpty ? "" : " \(rest)")
        }
        if id.hasPrefix("claude-") {
            let parts = id.split(separator: "-").dropFirst()
            let words = parts.filter { Int($0) == nil }.map { $0.capitalized }
            let nums = parts.filter { Int($0) != nil }.joined(separator: ".")
            return (["Claude"] + words).joined(separator: " ") + (nums.isEmpty ? "" : " \(nums)")
        }
        return id
    }
}
