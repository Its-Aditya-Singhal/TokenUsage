import Foundation

/// A small JSON reader that pulls out only the fields the scanner needs. Everything else is skipped without
/// building values, which is several times faster than decoding whole lines that carry message text.
struct JSONReader {
    let p: UnsafePointer<UInt8>
    let n: Int
    var i = 0

    init(_ p: UnsafePointer<UInt8>, _ n: Int) {
        self.p = p
        self.n = n
    }

    private static let quote: UInt8 = 0x22
    private static let backslash: UInt8 = 0x5C

    @inline(__always) mutating func skipSpace() {
        while i < n, p[i] == 0x20 || p[i] == 0x0A || p[i] == 0x0D || p[i] == 0x09 { i += 1 }
    }

    @inline(__always) mutating func take(_ c: UInt8) -> Bool {
        skipSpace()
        guard i < n, p[i] == c else { return false }
        i += 1
        return true
    }

    /// At an opening quote: the bytes between the quotes, left in place. nil when the string never ends.
    mutating func string() -> Range<Int>? {
        guard i < n, p[i] == JSONReader.quote else { return nil }
        let start = i + 1
        var j = start
        while j < n {
            guard let q = memchr(p + j, Int32(JSONReader.quote), n - j) else { return nil }
            let at = UnsafePointer<UInt8>(q.assumingMemoryBound(to: UInt8.self)) - p
            var slashes = 0
            var k = at - 1
            while k >= start, p[k] == JSONReader.backslash { slashes += 1; k -= 1 }
            if slashes % 2 == 0 {
                i = at + 1
                return start..<at
            }
            j = at + 1
        }
        return nil
    }

    /// Skips one value of any kind. false when the text ends first.
    mutating func skipValue() -> Bool {
        skipSpace()
        guard i < n else { return false }
        switch p[i] {
        case JSONReader.quote:
            return string() != nil
        case 0x7B, 0x5B:
            var depth = 0
            while i < n {
                switch p[i] {
                case JSONReader.quote:
                    guard string() != nil else { return false }
                    continue
                case 0x7B, 0x5B: depth += 1
                case 0x7D, 0x5D:
                    depth -= 1
                    if depth == 0 { i += 1; return true }
                default: break
                }
                i += 1
            }
            return false
        default:
            let start = i
            while i < n, p[i] != 0x2C, p[i] != 0x7D, p[i] != 0x5D, p[i] != 0x20, p[i] != 0x0A, p[i] != 0x0D { i += 1 }
            return i > start
        }
    }

    /// A number as the scanner counts it: anything that is not a number reads as 0 and is skipped.
    mutating func number() -> Double? {
        skipSpace()
        guard i < n else { return nil }
        let c = p[i]
        guard c == 0x2D || (c >= 0x30 && c <= 0x39) else {
            return skipValue() ? 0 : nil
        }
        let start = i
        var v: UInt64 = 0
        var simple = true
        var digits = 0
        while i < n {
            let d = p[i]
            if d >= 0x30, d <= 0x39 {
                v = v &* 10 &+ UInt64(d - 0x30)
                digits += 1
                i += 1
            } else if d == 0x2C || d == 0x7D || d == 0x5D || d == 0x20 || d == 0x0A || d == 0x0D {
                break
            } else {
                simple = false
                i += 1
            }
        }
        if simple, digits > 0, digits < 18, p[start] != 0x2D { return Double(v) }
        let s = String(decoding: UnsafeBufferPointer(start: p + start, count: i - start), as: UTF8.self)
        return Double(s) ?? 0
    }

    /// The key's bytes equal `name`.
    @inline(__always) func equals(_ r: Range<Int>, _ name: StaticString) -> Bool {
        r.count == name.utf8CodeUnitCount && memcmp(p + r.lowerBound, name.utf8Start, r.count) == 0
    }

    /// A string value as text; nil (value skipped) when it is not a string.
    mutating func text() -> String? {
        skipSpace()
        guard i < n else { return nil }
        guard p[i] == JSONReader.quote else {
            _ = skipValue()
            return nil
        }
        guard let r = string() else { return nil }
        return decode(r)
    }

    func decode(_ r: Range<Int>) -> String {
        let buf = UnsafeBufferPointer(start: p + r.lowerBound, count: r.count)
        if memchr(p + r.lowerBound, Int32(JSONReader.backslash), r.count) == nil {
            return String(decoding: buf, as: UTF8.self)
        }
        var quoted = Data([JSONReader.quote])
        quoted.append(contentsOf: buf)
        quoted.append(JSONReader.quote)
        return (try? JSONDecoder().decode(String.self, from: quoted)) ?? String(decoding: buf, as: UTF8.self)
    }

    /// Reads the object at the cursor, calling `field` with each key. `field` must consume the value.
    /// false when the text is not a complete object.
    mutating func object(_ field: (inout JSONReader, Range<Int>) -> Bool) -> Bool {
        guard take(0x7B) else { return false }
        skipSpace()
        if i < n, p[i] == 0x7D { i += 1; return true }
        while true {
            skipSpace()
            guard let key = string() else { return false }
            guard take(0x3A) else { return false }
            guard field(&self, key) else { return false }
            skipSpace()
            guard i < n else { return false }
            if p[i] == 0x2C { i += 1; continue }
            if p[i] == 0x7D { i += 1; return true }
            return false
        }
    }
}

/// Finds lines worth parsing without looking at their content: any of a few byte strings.
struct LineFilter {
    private let anchor: [UInt8]
    private let needles: [(bytes: [UInt8], at: Int)]

    /// `anchor` is a short run of bytes that sits at offset `at` in each needle.
    init(anchor: String, needles: [(String, Int)]) {
        self.anchor = Array(anchor.utf8)
        self.needles = needles.map { (Array($0.0.utf8), $0.1) }
    }

    func matches(_ p: UnsafePointer<UInt8>, _ n: Int) -> Bool {
        let k = anchor.count
        guard n >= k else { return false }
        let a0 = SIMD16<UInt8>(repeating: anchor[0])
        let a1 = SIMD16<UInt8>(repeating: anchor[1])
        let a2 = SIMD16<UInt8>(repeating: k > 2 ? anchor[2] : 0)
        var i = 0
        let raw = UnsafeRawPointer(p)
        while i + 16 + k - 1 <= n {
            var m = raw.loadUnaligned(fromByteOffset: i, as: SIMD16<UInt8>.self) .== a0
            m .&= raw.loadUnaligned(fromByteOffset: i + 1, as: SIMD16<UInt8>.self) .== a1
            if k > 2 { m .&= raw.loadUnaligned(fromByteOffset: i + 2, as: SIMD16<UInt8>.self) .== a2 }
            if any(m) {
                for lane in 0..<16 where m[lane] && verify(p, n, i + lane) { return true }
            }
            i += 16
        }
        while i + k <= n {
            var ok = true
            for j in 0..<k where p[i + j] != anchor[j] { ok = false; break }
            if ok, verify(p, n, i) { return true }
            i += 1
        }
        return false
    }

    private func verify(_ p: UnsafePointer<UInt8>, _ n: Int, _ at: Int) -> Bool {
        for nd in needles {
            let s = at - nd.at
            if s >= 0, s + nd.bytes.count <= n, memcmp(p + s, nd.bytes, nd.bytes.count) == 0 { return true }
        }
        return false
    }
}
