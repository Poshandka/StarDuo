import SwiftUI

/// Keep long settings lists and cloud prompts scrollable even in a short window.
struct PcLauncherHome<Status: View, Rows: View>: View {
    let icon: UIImage?
    let name: String
    let version: String
    let startRequested: Bool
    let play: (StarDuoLaunchDestination) -> Void
    @ViewBuilder let status: () -> Status
    @ViewBuilder let rows: () -> Rows

    var body: some View {
        GeometryReader { space in
            let compact = space.size.width < 660
            let short = space.size.height < 520
            let width = min(490, max(255, space.size.width * 0.357))
            HStack(spacing: 0) {
                if !compact {
                    ScrollView {
                        launchArea(compact: false, short: short)
                            .padding(.horizontal, short ? 16 : 24)
                            .padding(.top, short ? 10 : 32)
                            .padding(.bottom, short ? 12 : 96)
                            .frame(maxWidth: .infinity, minHeight: space.size.height)
                    }
                    .frame(width: width)
                    .background { ValleyBackground(compact: false).ignoresSafeArea() }
                }
                List {
                    if compact {
                        launchArea(compact: true, short: false)
                            .padding(.top, 2)
                            .frame(maxWidth: .infinity)
                            .listRowInsets(EdgeInsets())
                            .listRowBackground(Color.clear)
                            .anchorPreference(key: LaunchAreaBounds.self, value: .bounds) { $0 }
                    }
                    Group { rows() }.disabled(startRequested)
                }
                .listStyle(.insetGrouped)
                .listSectionSpacing(short ? 5 : (compact ? 4 : 8))
                .environment(\.defaultMinListRowHeight, compact || short ? 48 : 52)
                .contentMargins(.horizontal, compact ? 15 : (short ? 14 : min(36, space.size.width * 0.03)), for: .scrollContent)
                .contentMargins(.top, compact ? 0 : (short ? 8 : 20), for: .scrollContent)
                .scrollContentBackground(.hidden)
                .backgroundPreferenceValue(LaunchAreaBounds.self) { bounds in
                    if let bounds {
                        GeometryReader { proxy in
                            let header = proxy[bounds]
                            let top = space.safeAreaInsets.top + 12
                            ValleyBackground(compact: true)
                                .frame(height: header.height + top)
                                .offset(y: header.minY - top)
                        }
                    }
                }
            }
        }
        .background(Color(red: 0.035, green: 0.043, blue: 0.051).ignoresSafeArea())
    }

    private func launchArea(compact: Bool, short: Bool) -> some View {
        let inline = compact || short
        let side: CGFloat = compact ? 76 : (short ? 58 : 120)
        let layout = inline ? AnyLayout(HStackLayout(spacing: short ? 12 : 18))
                            : AnyLayout(VStackLayout(spacing: 18))
        return VStack(spacing: compact ? 18 : (short ? 14 : 38)) {
            layout {
                if let icon {
                    Image(uiImage: icon).resizable()
                        .frame(width: side, height: side)
                        .clipShape(RoundedRectangle(cornerRadius: side * 0.24, style: .continuous))
                        .shadow(color: .black.opacity(0.38), radius: 16, y: 8)
                        .background { if !inline { LaunchStars() } }
                        .accessibilityHidden(true)
                }
                VStack(alignment: inline ? .leading : .center, spacing: 4) {
                    Text(name).font(short ? .title2.bold() : (compact ? .title.bold() : .largeTitle.bold()))
                        .lineLimit(1).minimumScaleFactor(0.6)
                    if !version.isEmpty {
                        Text("版本 \(version)").font(.subheadline).foregroundStyle(.white.opacity(0.7))
                            .lineLimit(1).minimumScaleFactor(0.7)
                    }
                }
            }
            VStack(spacing: short ? 6 : (compact ? 9 : 14)) {
                LaunchActions(compact: inline, play: play)
                    .disabled(startRequested)
                if startRequested { status() }
            }
            .frame(maxWidth: compact ? 370 : 284)
            .padding(.horizontal, compact ? 12 : 0)
        }
    }
}

private struct LaunchAreaBounds: PreferenceKey {
    static var defaultValue: Anchor<CGRect>? { nil }
    static func reduce(value: inout Anchor<CGRect>?, nextValue: () -> Anchor<CGRect>?) {
        value = value ?? nextValue()
    }
}

private struct LaunchActions: View {
    let compact: Bool
    let play: (StarDuoLaunchDestination) -> Void

    var body: some View {
        let running = starduo_launcher_has_running_game()
        let resume = !running && starduo_launcher_can_resume()
        let shape = RoundedRectangle(cornerRadius: compact ? 21 : 24, style: .continuous)
        VStack(spacing: 3) {
            Button { play(resume ? .latest : .title) } label: {
                VStack(spacing: 4) {
                    HStack(spacing: 7) {
                        Image(systemName: "play.fill").imageScale(.small).accessibilityHidden(true)
                        Text(running ? "返回游戏" : (resume ? "继续游戏" : saveSettingsText("Start now")))
                    }
                    .font(compact ? .headline : .title3.weight(.semibold))
                    if resume {
                        let time = CheckpointInfo.savedTime(starduo_launcher_saved_at())
                        let place = CheckpointInfo.place(starduo_launcher_saved_location() ?? "")
                        Text([time, place].filter { !$0.isEmpty }.joined(separator: " · "))
                            .font(.subheadline).monospacedDigit().foregroundStyle(.white.opacity(0.93))
                            .lineLimit(2).minimumScaleFactor(0.86)
                    }
                }
                .multilineTextAlignment(.center)
                .padding(.horizontal, 12)
                .padding(.vertical, 10)
                .frame(maxWidth: .infinity, minHeight: resume ? (compact ? 68 : 76) : (compact ? 50 : 56))
                .background(LinearGradient(colors: [Color(red: 0.10, green: 0.55, blue: 0.97),
                                                   Color(red: 0.02, green: 0.41, blue: 0.87)],
                                           startPoint: .top, endPoint: .bottom), in: shape)
                .overlay { shape.strokeBorder(.white.opacity(0.16), lineWidth: 1) }
                .shadow(color: .black.opacity(0.18), radius: 9, y: 5)
                .contentShape(shape)
            }
            .accessibilityIdentifier(resume ? "launcher.resume.latest" : "launcher.start")
            if resume {
                Button { play(.title) } label: {
                    Text("进入主菜单")
                        .font(.subheadline.weight(.medium)).foregroundStyle(.white.opacity(0.9))
                        .frame(maxWidth: .infinity, minHeight: 44).contentShape(Rectangle())
                }
                .accessibilityIdentifier("launcher.start")
            }
        }
        .buttonStyle(.plain)
        .foregroundStyle(.white)
    }
}

private struct ValleyBackground: View {
    let compact: Bool

    var body: some View {
        GeometryReader { space in
            let height = space.size.height
            let width = space.size.width
            let dark = Color(red: 0.04, green: 0.12, blue: 0.10)
            let scene = UIImage(named: compact ? "ValleyWide" : "ValleyTall")
            ZStack(alignment: .bottom) {
                LinearGradient(colors: [Color(red: 0.11, green: 0.26, blue: 0.22), dark],
                               startPoint: .top, endPoint: .bottom)
                if let scene {
                    // Fade the illustration within its own bounds so its top edge
                    // stays invisible in long, narrow iPad sidebars.
                    let imageHeight = compact ? height : min(height, width * scene.size.height / scene.size.width)
                    Image(uiImage: scene).resizable().interpolation(.none).scaledToFill()
                        .frame(width: width, height: imageHeight, alignment: .bottom)
                        .clipped()
                        .mask {
                            LinearGradient(stops: compact
                                ? [.init(color: .clear, location: 0), .init(color: .white, location: 0.4),
                                   .init(color: .clear, location: 0.94)]
                                : [.init(color: .clear, location: 0.39), .init(color: .white, location: 0.82)],
                                           startPoint: .top, endPoint: .bottom)
                        }
                        .offset(y: compact ? 0 : imageHeight * 0.11)
                        .opacity(compact ? 0.32 : 0.45)
                }
                if compact {
                    LinearGradient(colors: [.clear, Color(red: 0.035, green: 0.043, blue: 0.051)],
                                   startPoint: UnitPoint(x: 0.5, y: 0.55), endPoint: .bottom)
                }
            }
            .frame(width: width, height: height)
            .clipped()
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }
}

private struct LaunchStars: View {
    var body: some View {
        Canvas { context, size in
            let points = [(-41, 30, 6), (159, 75, 9), (146, 6, 5), (-24, 109, 7), (-65, 76, 3),
                          (-18, -19, 3), (180, 38, 3), (127, -32, 3), (174, 115, 3), (-46, -48, 3), (67, -50, 5)]
            for (x, y, side) in points {
                let center = CGPoint(x: size.width / 2 + CGFloat(x - 60), y: size.height / 2 + CGFloat(y - 60))
                let d = CGFloat(side)
                var star = Path()
                star.addRect(CGRect(x: center.x - 1, y: center.y - d / 2, width: 2, height: d))
                star.addRect(CGRect(x: center.x - d / 2, y: center.y - 1, width: d, height: 2))
                context.fill(star, with: .color(Color(red: 0.83, green: 1, blue: 0.76).opacity(0.6)))
            }
        }
        .frame(width: 270, height: 250)
        .allowsHitTesting(false)
    }
}
