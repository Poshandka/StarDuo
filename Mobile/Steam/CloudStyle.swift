import SwiftUI

// The two launchers use different system appearances. Keep the valley palette
// independent of their tint and give each button an explicit foreground colour.
enum CloudTheme {
    static let ink = Color(red: 0.27, green: 0.12, blue: 0.06)
    static let bark = Color(red: 0.48, green: 0.23, blue: 0.10)
    static let honey = Color(red: 1, green: 0.74, blue: 0.31)
    static let paper = Color(red: 1, green: 0.95, blue: 0.82)
    static let pine = Color(red: 0.05, green: 0.36, blue: 0.28)
    static let lake = Color(red: 0.08, green: 0.33, blue: 0.54)
    static let rust = Color(red: 0.61, green: 0.20, blue: 0.07)
}

// Square steps at the corners echo the wooden buttons on the home screen.
private struct Plank: Shape {
    let step: CGFloat

    func path(in rect: CGRect) -> Path {
        let s = min(step, min(rect.width, rect.height) / 4)
        var path = Path()
        path.addRect(rect.insetBy(dx: 2 * s, dy: 0))
        path.addRect(rect.insetBy(dx: s, dy: s))
        path.addRect(rect.insetBy(dx: 0, dy: 2 * s))
        return path
    }
}

// Draw at integer multiples of the pixel grid even when the heading scales.
struct CloudEmblem: View {
    @ScaledMetric(relativeTo: .title) private var scale: CGFloat = 2
    private static let rows = [
        ".......#####........", "......#wwwww#.......", ".....#wwwwwww#......",
        "....#wwwwwwwww##....", "..##wwwwwwwwwwwl#...", ".#wwwwwww##wwwll###.",
        "#wwwwwww#bb#wwlllll#", "#wwwwwwl#bb#lllllll#", "#wwwwlll#bb#llllllb#",
        "#lllll###bb###llbbb#", ".#lllb#bbbbbb#bbbb#.", "..#####bbbbbb#####..",
        ".......#bbbb#.......", "........#bb#........", ".........##........."
    ]

    var body: some View {
        let unit = min(3, max(2, scale.rounded()))
        Canvas { context, _ in
            for (y, row) in Self.rows.enumerated() {
                for (x, pixel) in row.enumerated() where pixel != "." {
                    let color: Color
                    switch pixel {
                    case "w": color = .white
                    case "l": color = Color(red: 0.65, green: 0.93, blue: 1)
                    case "b": color = Color(red: 0.31, green: 0.71, blue: 1)
                    default: color = Color(red: 0.07, green: 0.22, blue: 0.35)
                    }
                    context.fill(Path(CGRect(x: CGFloat(x) * unit, y: CGFloat(y) * unit,
                                             width: unit, height: unit)), with: .color(color))
                }
            }
        }.frame(width: 20 * unit, height: 15 * unit).accessibilityHidden(true)
    }
}

struct CloudBoard: View {
    var body: some View {
        ZStack {
            Plank(step: 5).fill(CloudTheme.ink)
            Plank(step: 4).fill(CloudTheme.bark).padding(2)
            Plank(step: 4).fill(CloudTheme.honey).padding(5).padding(.bottom, 3)
            Plank(step: 3).fill(CloudTheme.bark).padding(8).padding(.bottom, 3)
            Plank(step: 3).fill(LinearGradient(colors: [CloudTheme.paper, Color(red: 1, green: 0.88, blue: 0.63)],
                                               startPoint: .top, endPoint: .bottom))
                .padding(10).padding(.bottom, 3)
        }.shadow(color: .black.opacity(0.22), radius: 8, y: 6)
    }
}

struct CloudButtonStyle: ButtonStyle {
    var primary = false
    var compact = false
    @Environment(\.isEnabled) private var enabled

    func makeBody(configuration: Configuration) -> some View {
        let face = primary ? CloudTheme.pine : CloudTheme.honey
        let edge = primary ? Color(red: 0.03, green: 0.21, blue: 0.20) : CloudTheme.bark
        let depth: CGFloat = configuration.isPressed ? 1 : 4
        configuration.label
            .font(compact ? .subheadline.bold() : .headline)
            .multilineTextAlignment(.center)
            .foregroundStyle(primary ? .white : CloudTheme.ink)
            .padding(.horizontal, compact ? 13 : 15)
            .padding(.vertical, 9)
            .frame(maxWidth: compact ? nil : .infinity, minHeight: compact ? 44 : 52)
            .background {
                ZStack {
                    Plank(step: 3).fill(primary ? edge : CloudTheme.ink)
                    Plank(step: 3).fill(edge).padding(2)
                    Plank(step: 2).fill(face).overlay(alignment: .top) {
                        Rectangle().fill(.white.opacity(0.37)).frame(height: 2).padding(.horizontal, 4)
                    }.padding(2).padding(.bottom, depth)
                }
            }
            .contentShape(Rectangle())
            .offset(y: configuration.isPressed ? 2 : 0)
            .opacity(enabled ? 1 : 0.68)
    }
}
