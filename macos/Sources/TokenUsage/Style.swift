import AppKit
import SwiftUI

enum Palette {
    static let colors: [Color] = [
        Color(red: 0.66, green: 0.55, blue: 1.00),  // purple
        Color(red: 1.00, green: 0.40, blue: 0.45),  // coral red
        Color(red: 0.28, green: 0.87, blue: 0.62),  // green
        Color(red: 1.00, green: 0.62, blue: 0.28),  // orange
        Color(red: 0.33, green: 0.65, blue: 1.00),  // blue
        Color(red: 0.98, green: 0.82, blue: 0.30),  // yellow
        Color(red: 0.25, green: 0.82, blue: 0.84),  // teal
        Color(red: 1.00, green: 0.48, blue: 0.78),  // pink
    ]
    static func color(_ i: Int) -> Color { colors[((i % colors.count) + colors.count) % colors.count] }
}

enum Fmt {
    static func money(_ v: Double, _ symbol: String) -> String {
        let a = abs(v)
        let sign = v < 0 ? "−" : ""
        if a < 1_000 { return sign + symbol + String(format: "%.2f", a) }
        if a < 100_000 {
            let f = NumberFormatter()
            f.numberStyle = .decimal
            f.maximumFractionDigits = 0
            return sign + symbol + (f.string(from: NSNumber(value: a.rounded())) ?? "\(Int(a))")
        }
        if a < 1_000_000 { return sign + symbol + String(format: "%.0fK", a / 1_000) }
        return sign + symbol + String(format: "%.2fM", a / 1_000_000)
    }

    /// Shorter form for the ring labels.
    static func moneyShort(_ v: Double, _ symbol: String) -> String {
        let a = abs(v)
        if a < 10 { return symbol + String(format: "%.2f", a) }
        if a < 1_000 { return symbol + String(format: "%.0f", a) }
        if a < 1_000_000 { return symbol + String(format: a < 10_000 ? "%.1fK" : "%.0fK", a / 1_000) }
        return symbol + String(format: "%.1fM", a / 1_000_000)
    }

    static func percent(_ f: Double) -> String {
        "\(Int((f * 100).rounded()))%"
    }

    static func tokens(_ v: Double) -> String {
        switch v {
        case ..<1_000: return "\(Int(v))"
        case ..<1_000_000: return String(format: v < 10_000 ? "%.1fK" : "%.0fK", v / 1_000)
        case ..<1_000_000_000: return String(format: v < 10_000_000 ? "%.2fM" : "%.1fM", v / 1_000_000)
        default: return String(format: "%.2fB", v / 1_000_000_000)
        }
    }

    static func rate(_ v: Double) -> String {
        if v == 0 { return "—" }
        if v < 0.1 { return String(format: "%.3f", v) }
        return String(format: "%.2f", v)
    }
}

/// Motion that respects the system Reduce Motion setting.
enum Motion {
    static var reduced: Bool { NSWorkspace.shared.accessibilityDisplayShouldReduceMotion }
    /// `full` normally, a short fade when Reduce Motion is on.
    static func pick(_ full: Animation) -> Animation { reduced ? .easeOut(duration: 0.15) : full }
}

extension Color {
    /// Over-budget and alert text.
    static let statusRed = Color(red: 1, green: 0.45, blue: 0.45)
    static let panel = Color.black
    static let dim = Color.white.opacity(0.6)
    static let faint = Color.white.opacity(0.07)
}
