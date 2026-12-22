import SwiftUI

/// The content of the card that slides out of the collapsed tab. The shape behind it is the notch itself.
struct PeekCard: View {
    @EnvironmentObject var model: AppModel
    let peek: Peek

    var body: some View {
        let color = peek.colorIndex.map { Palette.color($0) } ?? Color.white
        HStack(spacing: 11) {
            ZStack {
                Circle().stroke(color.opacity(0.25), lineWidth: 3)
                if peek.colorIndex != nil {
                    Circle().trim(from: 0, to: 0.82)
                        .stroke(color, style: StrokeStyle(lineWidth: 3, lineCap: .round))
                        .rotationEffect(.degrees(-90))
                }
                Image(systemName: peek.icon)
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(.white)
            }
            .frame(width: 32, height: 32)

            VStack(alignment: .leading, spacing: 2) {
                Text(peek.title)
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(.white)
                    .lineLimit(2)
                    .fixedSize(horizontal: false, vertical: true)
                Text(peek.detail)
                    .font(.system(size: 11))
                    .foregroundStyle(Color.dim)
                    .lineLimit(1)
                    .minimumScaleFactor(0.85)
            }
            Spacer(minLength: 0)
        }
        .padding(.leading, 16)
        .padding(.trailing, 20)
        .frame(width: Layout.peekW, height: Layout.peekH)
        .contentShape(Rectangle())
        .onTapGesture { model.activatePeek() }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(peek.title). \(peek.detail)")
        .accessibilityAddTraits(.isButton)
        .accessibilityAction { model.activatePeek() }
    }
}
