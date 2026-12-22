import SwiftUI

/// A notch that grows out of the screen's right edge, with concave flares where it meets the edge.
struct SideNotchShape: Shape {
    var w: CGFloat
    var h: CGFloat
    let cy: CGFloat

    var animatableData: AnimatablePair<CGFloat, CGFloat> {
        get { AnimatablePair(w, h) }
        set { w = newValue.first; h = newValue.second }
    }

    func path(in rect: CGRect) -> Path {
        var p = Path()
        guard w > 0.5, h > 0.5 else { return p }
        let right = rect.maxX
        let left = right - w
        let top = cy - h / 2
        let bottom = cy + h / 2
        let f = min(12, w * 0.45, h * 0.2)
        let r = max(0, min(Layout.cornerR, w - f, h / 2))
        p.move(to: CGPoint(x: right, y: top - f))
        p.addQuadCurve(to: CGPoint(x: right - f, y: top), control: CGPoint(x: right, y: top))
        p.addLine(to: CGPoint(x: left + r, y: top))
        p.addArc(tangent1End: CGPoint(x: left, y: top), tangent2End: CGPoint(x: left, y: top + r), radius: r)
        p.addLine(to: CGPoint(x: left, y: bottom - r))
        p.addArc(tangent1End: CGPoint(x: left, y: bottom), tangent2End: CGPoint(x: left + r, y: bottom), radius: r)
        p.addLine(to: CGPoint(x: right - f, y: bottom))
        p.addQuadCurve(to: CGPoint(x: right, y: bottom + f), control: CGPoint(x: right, y: bottom))
        p.closeSubpath()
        return p
    }
}

/// Fills the corner between two joined shapes with a concave curve.
struct InverseCorner: Shape {
    /// true: filled corner is at the bottom-right; false: top-right.
    let bottom: Bool

    func path(in r: CGRect) -> Path {
        var p = Path()
        if bottom {
            p.move(to: CGPoint(x: r.maxX, y: r.minY))
            p.addLine(to: CGPoint(x: r.maxX, y: r.maxY))
            p.addLine(to: CGPoint(x: r.minX, y: r.maxY))
            p.addQuadCurve(to: CGPoint(x: r.maxX, y: r.minY), control: CGPoint(x: r.maxX, y: r.maxY))
        } else {
            p.move(to: CGPoint(x: r.maxX, y: r.maxY))
            p.addLine(to: CGPoint(x: r.maxX, y: r.minY))
            p.addLine(to: CGPoint(x: r.minX, y: r.minY))
            p.addQuadCurve(to: CGPoint(x: r.maxX, y: r.maxY), control: CGPoint(x: r.maxX, y: r.minY))
        }
        p.closeSubpath()
        return p
    }
}

