import Foundation

/// One bar of the spend chart. Money is in the display currency.
struct Slot: Identifiable, Equatable, Sendable {
    let start: Date
    let end: Date
    var spent: Double = 0
    var tokens: Double = 0
    /// Spend per model id.
    var byModel: [String: Double] = [:]
    var id: Date { start }
}

struct ProjectUsage: Identifiable, Equatable, Sendable {
    /// Project path; "" when the log named none.
    let id: String
    let name: String
    var spent: Double
    var tokens: Double
    var requests: Int
}

struct Forecast: Equatable, Sendable {
    enum Kind: Sendable { case endOfDay, per30Days, perDay }
    let kind: Kind
    let value: Double
}

/// Everything the Insights panel and the hover card show about one period. Money is in the display currency.
struct Insights: Equatable, Sendable {
    var period: Period = .today
    var spent: Double = 0
    var budget: Double = 0
    var tokens: Double = 0
    var requests: Int = 0
    /// Hours of today, or days of the week/month, oldest first. Future hours of today are included, empty.
    var slots: [Slot] = []
    /// Spend in the comparable stretch before this period; nil when the logs do not reach back that far.
    var previous: Double?
    var forecast: Forecast?
    /// Same forecast per model id.
    var forecastByModel: [String: Double] = [:]
    /// Highest spend first.
    var projects: [ProjectUsage] = []
    /// What cache reads and writes saved against sending the same tokens uncached. 0 when nothing was saved.
    var cacheSaved: Double = 0
    /// Share of prompt tokens served from cache, 0...1.
    var cacheHitRate: Double = 0
    var lastHour: Double = 0
    /// Date of the newest record per model id.
    var lastActivity: [String: Date] = [:]
    /// false in Manual mode, which has totals but no times: hide the chart, the delta and the forecast.
    var hasHistory: Bool = true

    /// Bars for one model, for the hover card.
    func history(of model: String) -> [Double] { slots.map { $0.byModel[model] ?? 0 } }
}

enum Analytics {
    // MARK: project names

    static let tempPrefixes = ["/tmp", "/private/tmp", "/private/var/folders", "/var/folders"]

    /// The id all temporary folders share.
    static let tempID = "/tmp"

    /// Project id for a path: temporary folders collapse into one.
    static func projectID(_ path: String) -> String {
        for p in tempPrefixes where path == p || path.hasPrefix(p + "/") { return tempID }
        return path
    }

    /// Display name from the path string alone. The home folder is "Home", temporary folders "Temporary", no path "Unknown".
    static func projectName(_ path: String, home: String = FileManager.default.homeDirectoryForCurrentUser.path) -> String {
        if path.isEmpty { return "Unknown" }
        if projectID(path) == tempID { return "Temporary" }
        let p = trimmed(path)
        if p == trimmed(home) { return "Home" }
        return lastComponent(p)
    }

    private static func trimmed(_ p: String) -> String {
        var p = Substring(p)
        while p.count > 1, p.hasSuffix("/") { p = p.dropLast() }
        return String(p)
    }

    private static func lastComponent(_ p: String) -> String {
        guard let i = p.lastIndex(of: "/") else { return p }
        let name = p[p.index(after: i)...]
        return name.isEmpty ? "/" : String(name)
    }

    private static func parentName(_ p: String) -> String {
        let t = trimmed(p)
        guard let i = t.lastIndex(of: "/") else { return "" }
        return lastComponent(trimmed(String(t[..<i])))
    }

    /// Names for project ids; two projects that end in the same folder name get `parent/name`.
    static func projectNames(_ ids: [String], home: String) -> [String: String] {
        var names: [String: String] = [:]
        var byName: [String: [String]] = [:]
        for id in ids {
            let n = projectName(id, home: home)
            names[id] = n
            byName[n, default: []].append(id)
        }
        for (n, group) in byName where group.count > 1 {
            for id in group {
                let parent = parentName(id)
                if !parent.isEmpty, parent != "/" { names[id] = parent + "/" + n }
            }
        }
        return names
    }

    // MARK: live

    /// Live mode. One pass over the records; only visible models known in settings count.
    static func insights(records: [UsageRecord], settings: Settings, now: Date = Date(),
                         calendar: Calendar = .current,
                         home: String = FileManager.default.homeDirectoryForCurrentUser.path) -> Insights {
        let period = settings.period
        var out = Insights(period: period)

        struct M {
            let id: String
            let rates: Rates
            let threshold: Double?
            let longRates: Rates
            let budget: Double
        }
        var models: [M] = []
        var modelIndex: [String: Int] = [:]
        for m in settings.models where m.visible && modelIndex[m.id] == nil {
            modelIndex[m.id] = models.count
            models.append(M(id: m.id, rates: m.rates, threshold: m.longThreshold, longRates: m.longRates ?? m.rates,
                            budget: m.monthlyBudget))
        }
        let nm = models.count
        let fx = settings.rate

        // Slot edges, once.
        let sod = calendar.startOfDay(for: now)
        var edges: [Double] = []
        switch period {
        case .today:
            let end = calendar.date(byAdding: .day, value: 1, to: sod) ?? sod.addingTimeInterval(86_400)
            let hours = max(1, Int(((end.timeIntervalSince(sod)) / 3600).rounded()))
            for i in 0..<hours {
                edges.append((calendar.date(byAdding: .hour, value: i, to: sod) ?? sod.addingTimeInterval(Double(i) * 3600)).timeIntervalSince1970)
            }
            edges.append(end.timeIntervalSince1970)
        case .week, .month:
            let n = period.days
            let first = calendar.date(byAdding: .day, value: -(n - 1), to: sod) ?? sod
            for i in 0...n {
                edges.append((calendar.date(byAdding: .day, value: i, to: first) ?? first.addingTimeInterval(Double(i) * 86_400)).timeIntervalSince1970)
            }
        }
        let slotCount = edges.count - 1
        let start = edges[0]
        let nowT = now.timeIntervalSince1970
        let sodT = sod.timeIntervalSince1970
        let elapsedToday = nowT - sodT

        // The stretch to compare against.
        var prevStart = 0.0, prevEnd = 0.0
        var hasPrevWindow = true
        switch period {
        case .today:
            prevStart = (calendar.date(byAdding: .day, value: -1, to: sod) ?? sod.addingTimeInterval(-86_400)).timeIntervalSince1970
            prevEnd = min(prevStart + elapsedToday, sodT)
        case .week:
            prevStart = (calendar.date(byAdding: .day, value: -7, to: Date(timeIntervalSince1970: start)) ?? Date(timeIntervalSince1970: start - 7 * 86_400)).timeIntervalSince1970
            prevEnd = start
        case .month:
            hasPrevWindow = false
        }

        // Today's forecast looks at the 14 days before it.
        let histDays = 14
        var dayEdges: [Double] = []
        var dayCut: [Double] = []
        if period == .today {
            for i in 0...histDays {
                dayEdges.append((calendar.date(byAdding: .day, value: i - histDays, to: sod) ?? sod.addingTimeInterval(Double(i - histDays) * 86_400)).timeIntervalSince1970)
            }
            for d in 0..<histDays { dayCut.append(min(dayEdges[d] + elapsedToday, dayEdges[d + 1])) }
        }
        let histStart = dayEdges.first ?? start

        func slot(_ t: Double) -> Int {
            // Last edge <= t, clamped into the slots.
            var lo = 0, hi = slotCount
            while hi - lo > 1 {
                let mid = (lo + hi) >> 1
                if edges[mid] <= t { lo = mid } else { hi = mid }
            }
            return lo
        }
        func histDay(_ t: Double) -> Int {
            var lo = 0, hi = histDays
            while hi - lo > 1 {
                let mid = (lo + hi) >> 1
                if dayEdges[mid] <= t { lo = mid } else { hi = mid }
            }
            return lo
        }

        // Accumulators.
        var slotSpent = [Double](repeating: 0, count: slotCount)
        var slotTokens = [Double](repeating: 0, count: slotCount)
        var slotModel = [Double](repeating: 0, count: slotCount * nm)
        var modelSpent = [Double](repeating: 0, count: nm)
        var modelUsed = [Bool](repeating: false, count: nm)
        var modelFirstSlot = [Int](repeating: Int.max, count: nm)
        var lastSeen = [Double](repeating: -.infinity, count: nm)
        var histTotal = [Double](repeating: 0, count: nm * histDays)
        var histAfter = [Double](repeating: 0, count: nm * histDays)

        var spent = 0.0, tokens = 0.0, requests = 0
        var prevSpent = 0.0, anyBefore = false
        var lastHour = 0.0
        var promptTotal = 0.0, cacheReadTotal = 0.0, saved = 0.0

        var projectIndex: [String: Int] = [:]
        var projectIDs: [String] = []
        var pSpent: [Double] = [], pTokens: [Double] = [], pReq: [Int] = []
        var lastProjectKey = ""
        var lastProjectIdx = -1

        var lastModelKey = ""
        var lastModelIdx = -1

        for r in records {
            let mi: Int
            if lastModelIdx >= 0 && r.model == lastModelKey {
                mi = lastModelIdx
            } else if let i = modelIndex[r.model] {
                mi = i
                lastModelKey = r.model
                lastModelIdx = i
            } else {
                continue
            }
            let t = r.date.timeIntervalSince1970
            if t > lastSeen[mi] { lastSeen[mi] = t }

            let tk = r.tokens
            let prompt = tk.input + tk.cacheWrite5m + tk.cacheWrite1h + tk.cacheRead
            let m = models[mi]
            let rt = (m.threshold.map { prompt > $0 } ?? false) ? m.longRates : m.rates
            let promptCost = tk.input * rt.input + tk.cacheWrite5m * rt.cacheWrite5m + tk.cacheWrite1h * rt.cacheWrite1h
                + tk.cacheRead * rt.cacheRead
            let cost = (promptCost + tk.output * rt.output) / 1_000_000 * fx

            if t >= nowT - 3600 { lastHour += cost }

            if t >= start {
                let si = slot(t)
                spent += cost
                tokens += prompt + tk.output
                requests += 1
                slotSpent[si] += cost
                slotTokens[si] += prompt + tk.output
                slotModel[si * nm + mi] += cost
                modelSpent[mi] += cost
                modelUsed[mi] = true
                if cost > 0 && si < modelFirstSlot[mi] { modelFirstSlot[mi] = si }
                promptTotal += prompt
                cacheReadTotal += tk.cacheRead
                saved += (prompt * rt.input - promptCost) / 1_000_000 * fx

                var pi = lastProjectIdx
                if pi < 0 || r.project != lastProjectKey {
                    if let i = projectIndex[r.project] {
                        pi = i
                    } else {
                        pi = pSpent.count
                        projectIndex[r.project] = pi
                        projectIDs.append(r.project)
                        pSpent.append(0)
                        pTokens.append(0)
                        pReq.append(0)
                    }
                    lastProjectKey = r.project
                    lastProjectIdx = pi
                }
                pSpent[pi] += cost
                pTokens[pi] += prompt + tk.output
                pReq[pi] += 1
            } else {
                anyBefore = true
                if hasPrevWindow && t >= prevStart && t < prevEnd { prevSpent += cost }
                if period == .today && t >= histStart {
                    let d = histDay(t)
                    histTotal[mi * histDays + d] += cost
                    if t >= dayCut[d] { histAfter[mi * histDays + d] += cost }
                }
            }
        }

        // Slots.
        var slots: [Slot] = []
        slots.reserveCapacity(slotCount)
        for i in 0..<slotCount {
            var s = Slot(start: Date(timeIntervalSince1970: edges[i]), end: Date(timeIntervalSince1970: edges[i + 1]),
                         spent: slotSpent[i], tokens: slotTokens[i])
            for m in 0..<nm where slotModel[i * nm + m] != 0 { s.byModel[models[m].id] = slotModel[i * nm + m] }
            slots.append(s)
        }
        out.slots = slots
        out.spent = spent
        out.tokens = tokens
        out.requests = requests
        out.lastHour = lastHour
        out.cacheSaved = max(0, saved)
        out.cacheHitRate = promptTotal > 0 ? cacheReadTotal / promptTotal : 0
        var budget = 0.0
        for m in 0..<nm where modelUsed[m] { budget += models[m].budget * Double(period.days) / 30 * fx }
        out.budget = budget
        for m in 0..<nm where lastSeen[m] > -.infinity { out.lastActivity[models[m].id] = Date(timeIntervalSince1970: lastSeen[m]) }
        if hasPrevWindow && anyBefore { out.previous = prevSpent }

        // Forecasts.
        if spent > 0 {
            switch period {
            case .today:
                var after = 0.0
                var active = 0
                for d in 0..<histDays {
                    var total = 0.0, a = 0.0
                    for m in 0..<nm { total += histTotal[m * histDays + d]; a += histAfter[m * histDays + d] }
                    if total > 0 { active += 1; after += a }
                }
                if active > 0 { out.forecast = Forecast(kind: .endOfDay, value: spent + after / Double(active)) }
                for m in 0..<nm where modelSpent[m] > 0 {
                    var a = 0.0
                    var days = 0
                    for d in 0..<histDays where histTotal[m * histDays + d] > 0 {
                        days += 1
                        a += histAfter[m * histDays + d]
                    }
                    if days > 0 { out.forecastByModel[models[m].id] = modelSpent[m] + a / Double(days) }
                }
            case .week, .month:
                let first = slots.firstIndex { $0.spent > 0 } ?? 0
                func project(_ v: Double, from firstSlot: Int) -> Double {
                    let days = Double(max(1, slotCount - firstSlot))
                    return period == .week ? v / days * 30 : v / days
                }
                out.forecast = Forecast(kind: period == .week ? .per30Days : .perDay, value: project(spent, from: first))
                for m in 0..<nm where modelSpent[m] > 0 && modelFirstSlot[m] != Int.max {
                    out.forecastByModel[models[m].id] = project(modelSpent[m], from: modelFirstSlot[m])
                }
            }
        }

        // Projects.
        let ids = projectIDs.map(projectID)
        var merged: [String: ProjectUsage] = [:]
        for (i, id) in ids.enumerated() {
            var p = merged[id] ?? ProjectUsage(id: id, name: "", spent: 0, tokens: 0, requests: 0)
            p.spent += pSpent[i]
            p.tokens += pTokens[i]
            p.requests += pReq[i]
            merged[id] = p
        }
        let names = projectNames(Array(merged.keys), home: home)
        out.projects = merged.values.map { p in
            ProjectUsage(id: p.id, name: names[p.id] ?? p.id, spent: p.spent, tokens: p.tokens, requests: p.requests)
        }.sorted {
            if $0.spent != $1.spent { return $0.spent > $1.spent }
            if $0.name != $1.name { return $0.name < $1.name }
            return $0.id < $1.id
        }
        return out
    }

    // MARK: demo

    /// Deterministic noise in 0..<1.
    private static func noise(_ seed: String, _ i: Int) -> Double {
        var h = Fnv.hash(seed) &+ UInt64(truncatingIfNeeded: i) &* 0x9E3779B97F4A7C15
        h ^= h >> 30
        h = h &* 0xBF58476D1CE4E5B9
        h ^= h >> 27
        h = h &* 0x94D049BB133111EB
        h ^= h >> 31
        return Double(h >> 11) / Double(1 << 53)
    }

    /// Share of a work day's activity in an hour: quiet nights, a morning hump and a smaller afternoon one.
    private static func hourWeight(_ h: Double) -> Double {
        func hump(_ c: Double, _ w: Double) -> Double { exp(-pow((h - c) / w, 2) / 2) }
        return 0.03 + hump(10.5, 1.8) + 0.8 * hump(15.5, 2.2)
    }

    /// Demo mode and snapshots: a deterministic made-up history whose totals equal the rows' totals.
    static func spread(rows: [UsageRow], period: Period, now: Date = Date(),
                       calendar: Calendar = .current) -> Insights {
        var out = flat(rows: rows, period: period)
        out.hasHistory = true
        let sod = calendar.startOfDay(for: now)
        let nowT = now.timeIntervalSince1970

        // Slots and their relative weight, per row.
        var bounds: [(Date, Date)] = []
        switch period {
        case .today:
            let end = calendar.date(byAdding: .day, value: 1, to: sod) ?? sod.addingTimeInterval(86_400)
            let hours = max(1, Int((end.timeIntervalSince(sod) / 3600).rounded()))
            for i in 0..<hours {
                let a = calendar.date(byAdding: .hour, value: i, to: sod) ?? sod
                let b = i + 1 == hours ? end : (calendar.date(byAdding: .hour, value: i + 1, to: sod) ?? end)
                bounds.append((a, b))
            }
        case .week, .month:
            let first = calendar.date(byAdding: .day, value: -(period.days - 1), to: sod) ?? sod
            for i in 0..<period.days {
                let a = calendar.date(byAdding: .day, value: i, to: first) ?? first
                bounds.append((a, calendar.date(byAdding: .day, value: i + 1, to: first) ?? a.addingTimeInterval(86_400)))
            }
        }
        let n = bounds.count
        /// How much of a slot has happened by `now`, 0...1.
        func elapsed(_ i: Int) -> Double {
            let a = bounds[i].0.timeIntervalSince1970, b = bounds[i].1.timeIntervalSince1970
            return min(1, max(0, (nowT - a) / max(1, b - a)))
        }
        func weight(_ i: Int, _ seed: String) -> Double {
            let base: Double
            switch period {
            case .today:
                let hour = Double(calendar.component(.hour, from: bounds[i].0)) + 0.5
                base = hourWeight(hour)
            case .week, .month:
                base = calendar.isDateInWeekend(bounds[i].0) ? 0.35 : 1
            }
            return base * (0.7 + 0.6 * noise(seed, i)) * elapsed(i)
        }

        var slots = bounds.map { Slot(start: $0.0, end: $0.1) }
        var forecastBy: [String: Double] = [:]
        for row in rows {
            var w = (0..<n).map { weight($0, row.id) }
            var sum = w.reduce(0, +)
            if sum <= 0 { w = (0..<n).map { $0 == 0 ? 1 : 0 }; sum = 1 }
            let totalTokens = row.usage.total.total
            for i in 0..<n where w[i] > 0 {
                let share = w[i] / sum
                slots[i].spent += row.spent * share
                slots[i].tokens += totalTokens * share
                slots[i].byModel[row.id] = row.spent * share
            }
            // Whole-period weight against the weight so far gives the pace.
            switch period {
            case .today:
                let all = (0..<n).reduce(0.0) { acc, i in acc + hourWeight(Double(calendar.component(.hour, from: bounds[i].0)) + 0.5) * (0.7 + 0.6 * noise(row.id, i)) }
                forecastBy[row.id] = row.spent * min(all / max(sum, 0.0001), 20)
            case .week:
                forecastBy[row.id] = row.spent / 7 * 30
            case .month:
                forecastBy[row.id] = row.spent / 30
            }
        }
        out.slots = slots
        out.forecastByModel = out.spent > 0 ? forecastBy.filter { $0.value > 0 } : [:]
        if out.spent > 0 {
            switch period {
            case .today: out.forecast = Forecast(kind: .endOfDay, value: forecastBy.values.reduce(0, +))
            case .week: out.forecast = Forecast(kind: .per30Days, value: out.spent / 7 * 30)
            case .month: out.forecast = Forecast(kind: .perDay, value: out.spent / 30)
            }
            switch period {
            case .today: out.previous = out.spent * 0.86
            case .week: out.previous = out.spent * 1.12
            case .month: out.previous = nil
            }
        }

        // The last hour, by the day's shape.
        let hourNow = Double(calendar.component(.hour, from: now))
        let dayShare = hourWeight(hourNow + 0.5) / max(0.0001, (0..<24).reduce(0.0) { $0 + hourWeight(Double($1) + 0.5) })
        let perDay = period == .today ? out.spent : out.spent / Double(period.days)
        out.lastHour = perDay * dayShare

        let shares = [0.38, 0.26, 0.17, 0.12, 0.07]
        let names = ["web-app", "api-server", "mobile", "data-pipeline", "docs"]
        out.projects = zip(names, shares).map { name, share in
            ProjectUsage(id: "/Users/demo/code/" + name, name: name, spent: out.spent * share,
                         tokens: out.tokens * share, requests: Int((Double(out.requests) * share).rounded()))
        }
        out.cacheHitRate = out.tokens > 0 ? 0.72 : 0
        out.cacheSaved = out.spent * 0.45
        for (i, row) in rows.enumerated() {
            out.lastActivity[row.id] = i == 0 ? now : now.addingTimeInterval(-Double(7 + i * 23) * 60)
        }
        return out
    }

    /// Manual mode: totals only.
    static func flat(rows: [UsageRow], period: Period) -> Insights {
        var i = Insights(period: period, hasHistory: false)
        i.spent = rows.reduce(0) { $0 + $1.spent }
        i.budget = rows.reduce(0) { $0 + $1.budget }
        i.tokens = rows.reduce(0) { $0 + $1.usage.total.total }
        i.requests = rows.reduce(0) { $0 + $1.requests }
        return i
    }
}
