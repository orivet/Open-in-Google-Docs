import SwiftUI

/// The colours of orivet.io.
extension Color {
    init(_ hex: UInt32) { self.init(.sRGB, red: Double(hex >> 16 & 255) / 255, green: Double(hex >> 8 & 255) / 255, blue: Double(hex & 255) / 255) }
    static let background = Color(0x17181b), card = Color(0x202226), muted = Color(0x33363c), mutedHover = Color(0x3d4047)
    static let bright = Color(0xf5f6f8), brightHover = Color(0xdcdfe4), soft = Color(0xc3c7cf), subtle = Color(0x8f949e), faint = Color(0x6b7079)
    static let good = Color(0x4ade80), bad = Color(0xf87171)
}

enum InterWeight: String, CaseIterable { case medium = "Medium", semibold = "SemiBold", bold = "Bold" }

extension Font {
    static func inter(_ size: CGFloat, _ weight: InterWeight) -> Font { .custom("OGDInter" + weight.rawValue, fixedSize: size) }

    static func registerInter() {
        for weight in InterWeight.allCases {
            if let url = Bundle.main.url(forResource: weight.rawValue, withExtension: "ttf") { CTFontManagerRegisterFontsForURL(url as CFURL, .process, nil) }
        }
    }
}

extension Text {
    func style(_ size: CGFloat, _ weight: InterWeight, _ color: Color) -> Text { font(.inter(size, weight)).foregroundColor(color) }
}

struct LookStyle: ButtonStyle {
    enum Look { case primary, secondary, link }
    let look: Look
    var size: CGFloat = 13
    var radius: CGFloat = 10

    func makeBody(configuration: Configuration) -> some View { Face(style: self, configuration: configuration) }

    private struct Face: View {
        let style: LookStyle
        let configuration: Configuration
        @State private var hover = false

        var body: some View {
            configuration.label
                .font(.inter(style.size, .semibold))
                .lineLimit(1)
                .foregroundColor(text)
                .frame(maxWidth: style.look == .link ? nil : .infinity, maxHeight: .infinity)
                .background(RoundedRectangle(cornerRadius: style.radius, style: .continuous).fill(fill))
                .contentShape(Rectangle())
                .opacity(configuration.isPressed ? 0.8 : 1)
                .onHover { hover = $0 }
                .animation(.easeOut(duration: 0.12), value: hover)
        }

        private var text: Color {
            switch style.look {
            case .primary: return .background
            case .secondary: return .bright
            case .link: return hover ? .bright : .subtle
            }
        }

        private var fill: Color {
            switch style.look {
            case .primary: return hover ? .brightHover : .bright
            case .secondary: return hover ? .mutedHover : .muted
            case .link: return .clear
            }
        }
    }
}

/// A button with a text. The identifier lets the tests find it.
struct TextButton: View {
    let title: String
    let style: LookStyle
    let action: () -> Void

    init(_ title: String, _ look: LookStyle.Look = .secondary, size: CGFloat = 13, radius: CGFloat = 10, action: @escaping () -> Void) {
        self.title = title
        style = LookStyle(look: look, size: size, radius: radius)
        self.action = action
    }

    var body: some View { Button(title, action: action).buttonStyle(style).accessibilityIdentifier(title) }
}

/// The one big button of a window.
struct MainButton: View {
    let title: String
    let action: () -> Void

    var body: some View {
        TextButton(title, .primary, size: 15, radius: 12, action: action)
            .frame(height: 48)
            .keyboardShortcut(.defaultAction)
    }
}

/// nil value draws a running, indeterminate bar.
struct Bar: View {
    let value: Double?

    var body: some View {
        GeometryReader { area in
            ZStack(alignment: .leading) {
                Capsule().fill(Color.muted)
                if let value {
                    Capsule().fill(Color.bright).frame(width: max(6, area.size.width * min(1, value))).animation(.easeOut(duration: 0.25), value: value)
                } else {
                    TimelineView(.animation) { time in
                        let phase = (time.date.timeIntervalSinceReferenceDate * 0.75).truncatingRemainder(dividingBy: 1)
                        let eased = phase * phase * (3 - 2 * phase), length = area.size.width * 0.36
                        Capsule().fill(Color.bright).frame(width: length).offset(x: (area.size.width + length) * eased - length)
                    }
                }
            }
            .clipShape(Capsule())
        }
        .frame(height: 6)
    }
}

/// A picture from the bundle: the app mark or a file type.
struct Icon: View {
    let name: String
    let size: CGFloat

    var body: some View {
        Image(nsImage: Bundle.main.image(forResource: name) ?? NSImage()).resizable().interpolation(.high).frame(width: size, height: size)
    }
}

struct Check: View {
    @State private var shown = false

    var body: some View {
        Circle().fill(Color.good).frame(width: 40, height: 40)
            .overlay(Path { path in
                path.move(to: CGPoint(x: 11.9, y: 20.6))
                path.addLine(to: CGPoint(x: 17.5, y: 26.3))
                path.addLine(to: CGPoint(x: 28.8, y: 14.4))
            }.stroke(Color.background, style: StrokeStyle(lineWidth: 3.75, lineCap: .round, lineJoin: .round)))
            .scaleEffect(shown ? 1 : 0.6)
            .opacity(shown ? 1 : 0)
            .onAppear { withAnimation(.easeOut(duration: 0.3)) { shown = true } }
    }
}
