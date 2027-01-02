import SwiftUI

/// Keep long settings lists and cloud prompts scrollable even in a short window.
struct PcLauncherHome<Status: View, Rows: View>: View {
    let icon: UIImage?
    let name: String
    let version: String
    let startRequested: Bool
    let saveSettings: () -> Void
    let play: (StarDuoLaunchDestination) -> Void
    @ViewBuilder let status: () -> Status
    @ViewBuilder let rows: () -> Rows
    private let packaged = starduo_launcher_is_packaged()
    private let hasHome = starduo_launcher_has_home()
    @Environment(\.dismiss) private var dismiss

    // Keep Back outside the scrollable controls, also on compact phones.
    private var homeButton: some View {
        Button {
            guard !startRequested else { return }
            saveSettings()
            starduo_launcher_play_cancelled()
            dismiss()
        } label: {
            Label("返回首页", systemImage: "chevron.left")
                .labelStyle(.iconOnly)
                .font(.body.weight(.semibold))
                .foregroundStyle(.white)
                .frame(minWidth: 44, minHeight: 44)
                .background {
                    if UIDevice.current.userInterfaceIdiom == .pad {
                        Circle().fill(.white.opacity(0.12)).frame(width: 40, height: 40)
                    }
                }
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .disabled(startRequested)
        .accessibilityIdentifier("launcher.backHome")
    }

    private var navigationRow: some View {
        let pad = UIDevice.current.userInterfaceIdiom == .pad
        return HStack(spacing: 0) {
            if hasHome { homeButton }
            Spacer(minLength: 4)
            if !hasHome { ProjectLinks().disabled(startRequested) }
        }
        .padding(.leading, pad ? 12 : 0)
        .padding(.trailing, pad ? 10 : 6)
        .padding(.top, pad ? 12 : 0)
    }

    var body: some View {
        GeometryReader { space in
            let layout = LaunchLayout(size: space.size, packaged: packaged)
            HStack(spacing: 0) {
                if !layout.compact {
                    if hasHome {
                        VStack(spacing: 0) {
                            navigationRow
                            GeometryReader { pane in
                                ScrollView {
                                    launchArea(layout)
                                        .padding(.horizontal, layout.sideInset)
                                        .padding(.vertical, layout.short ? 6 : 20)
                                        .frame(maxWidth: .infinity, minHeight: pane.size.height)
                                }
                                .scrollBounceBehavior(.basedOnSize)
                            }
                            ProjectLinks()
                                .disabled(startRequested)
                                .padding(.bottom, layout.short ? 2 : 12)
                        }
                        .frame(width: layout.columnWidth)
                        .background { ValleyBackground(compact: false).ignoresSafeArea() }
                    } else {
                        ScrollView {
                            launchArea(layout)
                                .padding(.horizontal, layout.sideInset)
                                .padding(.top, layout.short ? 10 : 32)
                                .padding(.bottom, layout.short ? 12 : (packaged ? 134 : 96))
                                .frame(maxWidth: .infinity, minHeight: space.size.height)
                        }
                        .safeAreaInset(edge: .top, alignment: .leading, spacing: 0) {
                            // Constrain the spacer as well as the scrollable column.
                            navigationRow.frame(width: layout.columnWidth)
                        }
                        .frame(width: layout.columnWidth)
                        .background { ValleyBackground(compact: false).ignoresSafeArea() }
                    }
                }
                List {
                    if layout.compact {
                        launchArea(layout)
                            .padding(.top, layout.topInset)
                            .padding(.bottom, packaged && !layout.small ? 4 : 0)
                            .frame(maxWidth: .infinity)
                            .listRowInsets(EdgeInsets())
                            .listRowBackground(Color.clear)
                            .anchorPreference(key: LaunchAreaBounds.self, value: .bounds) { $0 }
                    }
                    Group { rows() }.disabled(startRequested)
                }
                .safeAreaInset(edge: .top, spacing: 0) {
                    if layout.compact {
                        if hasHome {
                            navigationRow
                                .background(alignment: .top) {
                                    LinearGradient(colors: [Color(red: 0.04, green: 0.18, blue: 0.14).opacity(0.94), .clear],
                                                   startPoint: .top, endPoint: .bottom)
                                        .ignoresSafeArea(edges: .top)
                                }
                        } else {
                            navigationRow.background(.ultraThinMaterial)
                        }
                    }
                }
                .listStyle(.insetGrouped)
                .listSectionSpacing(layout.sectionGap)
                .environment(\.defaultMinListRowHeight, layout.rowHeight)
                .contentMargins(.horizontal, layout.margin, for: .scrollContent)
                .contentMargins(.top, layout.compact ? 0 : (layout.short ? 8 : 20), for: .scrollContent)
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

    private func launchArea(_ metrics: LaunchLayout) -> some View {
        let compact = metrics.compact
        let short = metrics.short && !compact
        let inline = compact || short
        let nameRow = compact && hasHome
        let side: CGFloat = compact ? (nameRow || packaged ? 64 : 76) : (short ? 58 : 120)
        let layout = inline ? AnyLayout(HStackLayout(spacing: short ? 12 : 18))
                            : AnyLayout(VStackLayout(spacing: packaged ? 23 : 18))
        return VStack(spacing: metrics.actionGap) {
            layout {
                if let icon {
                    Image(uiImage: icon).resizable()
                        .frame(width: side, height: side)
                        .clipShape(RoundedRectangle(cornerRadius: side * 0.24, style: .continuous))
                        .shadow(color: .black.opacity(0.38), radius: 16, y: 8)
                        .background { if !inline { LaunchStars() } }
                        .accessibilityHidden(true)
                }
                if nameRow {
                    VStack(alignment: .leading, spacing: 0) {
                        HStack(alignment: .firstTextBaseline, spacing: 7) {
                            Text(name).font(.title2.bold()).layoutPriority(1)
                            if !version.isEmpty {
                                Text(verbatim: version).font(.subheadline).foregroundStyle(.white.opacity(0.7))
                            }
                        }
                        .lineLimit(1).minimumScaleFactor(0.72)
                        ProjectLinks().disabled(startRequested)
                    }
                } else {
                    VStack(alignment: inline ? .leading : .center, spacing: packaged ? 6 : 4) {
                        Text(name).font(short ? .title2.bold() : (compact ? .title.bold() : .largeTitle.bold()))
                            .lineLimit(1).minimumScaleFactor(0.6)
                        if !version.isEmpty {
                            Text("版本 \(version)").font(.subheadline).foregroundStyle(.white.opacity(0.7))
                                .lineLimit(1).minimumScaleFactor(0.7)
                        }
                    }
                }
            }
            .background { if hasHome && inline { LaunchStars().offset(y: -14) } }
            VStack(spacing: short ? 6 : (compact ? 9 : 14)) {
                LaunchActions(layout: metrics, play: play)
                    .disabled(startRequested)
                if startRequested { status() }
            }
            .frame(maxWidth: metrics.actionWidth)
            .padding(.horizontal, compact && !packaged ? 12 : 0)
        }
    }
}

// Share the builder artwork and destinations. Nothing is fetched when settings open.
private struct ProjectLinks: View {
    @Environment(\.openURL) private var openURL
    @State private var failed: Site?
    private let simple = starduo_launcher_has_home()

    private enum Site: String, Identifiable, CaseIterable {
        case github, redbook
        var id: String { rawValue }
        var title: String { self == .github ? "GitHub" : "小红书" }
        var url: URL {
            switch self {
            case .github: return URL(string: "https://github.com/Poshandka/StarDuo")!
            case .redbook: return URL(string: "https://xhslink.com/o/3VwQf1aEJ3h")!
            }
        }
    }

    var body: some View {
        HStack(spacing: 0) {
            Text(verbatim: "by Poshanka")
                .font(.footnote.weight(.medium))
                .foregroundStyle(.white.opacity(0.85))
                .lineLimit(1).minimumScaleFactor(0.75)
                .accessibilityLabel("StarDuo 作者 Poshanka")
                .padding(.trailing, 6)
            ForEach(Site.allCases) { site in
                Button {
                    openURL(site.url) { opened in
                        if !opened { failed = site }
                    }
                } label: {
                    Group {
                        if let icon = UIImage(named: "Author/" + site.rawValue) {
                            if simple && site == .github {
                                // Reuse the white mark from the bundled two-tone badge.
                                Color.white
                                    .mask {
                                        Image(uiImage: icon).resizable().interpolation(.high)
                                            .scaleEffect(1.22).clipShape(Circle())
                                            .compositingGroup().luminanceToAlpha()
                                    }
                                    .frame(width: 21, height: 21)
                            } else {
                                Image(uiImage: icon).renderingMode(.original)
                                    .resizable().interpolation(.none)
                                    .frame(width: simple ? 23 : 28, height: simple ? 23 : 28)
                            }
                        } else {
                            Text(verbatim: site.title).font(.caption.bold())
                                .foregroundStyle(.white)
                        }
                    }
                    .frame(width: 44, height: 44)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel(site == .github ? "StarDuo 的 GitHub 项目" : "作者的小红书主页")
                .accessibilityIdentifier("launcher.author." + site.rawValue)
            }
        }
        .alert(item: $failed) { site in
            Alert(title: Text("无法打开\(site.title)"), message: Text("可以复制链接，稍后在浏览器中打开。"),
                  primaryButton: .default(Text("复制链接")) { UIPasteboard.general.string = site.url.absoluteString },
                  secondaryButton: .cancel(Text("取消")))
        }
    }
}

private struct LaunchAreaBounds: PreferenceKey {
    static var defaultValue: Anchor<CGRect>? { nil }
    static func reduce(value: inout Anchor<CGRect>?, nextValue: () -> Anchor<CGRect>?) {
        value = value ?? nextValue()
    }
}

// Use the actual window size so iPad split views follow the same rules as phones.
private struct LaunchLayout {
    let packaged, compact, short, small: Bool
    let columnWidth, sideInset, topInset, margin, rowHeight, sectionGap: CGFloat
    let actionGap, actionWidth, menuGap: CGFloat

    init(size: CGSize, packaged: Bool) {
        self.packaged = packaged
        compact = size.width < 660
        short = size.height < 520
        small = compact && size.height < 710
        if packaged {
            columnWidth = min(510, max(266, size.width * (short ? 0.405 : 0.374)))
            sideInset = short ? 12 : 16
            topInset = small ? 28 : 16
            margin = compact ? (small ? 17 : 20) : (short ? 20 : min(40, size.width * 0.034))
            rowHeight = compact ? (small ? 53 : 55) : (short ? 51 : 56)
            sectionGap = compact ? 11 : (short ? 7 : 13)
            actionGap = compact || short ? (small ? 24 : 29) : 43
            actionWidth = compact ? (small ? 315 : 326) : (short ? 282 : 316)
            menuGap = small ? 7 : 10
        } else {
            // Keep the standalone app's shared settings screen at its original size.
            columnWidth = min(490, max(255, size.width * 0.357))
            sideInset = short ? 16 : 24
            topInset = small ? 0 : 6
            margin = compact ? 15 : (short ? 14 : min(36, size.width * 0.03))
            rowHeight = compact || short ? 48 : 52
            sectionGap = short ? 5 : (compact ? 4 : 8)
            actionGap = compact ? (small ? 22 : 42) : (short ? 26 : 38)
            actionWidth = compact ? 370 : (starduo_launcher_can_resume() ? 316 : 284)
            menuGap = 3
        }
    }
}

private struct LaunchActions: View {
    let layout: LaunchLayout
    let play: (StarDuoLaunchDestination) -> Void

    var body: some View {
        let running = starduo_launcher_has_running_game()
        let resume = !running && starduo_launcher_can_resume()
        VStack(spacing: layout.menuGap) {
            Button { play(resume ? .latest : .title) } label: {
                if resume {
                    ResumeCard(short: !layout.compact && (layout.short || layout.columnWidth < 330))
                } else {
                    playLabel(running: running)
                }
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

    private func playLabel(running: Bool) -> some View {
        let compact = layout.compact || layout.short
        let packaged = layout.packaged
        let shape = RoundedRectangle(cornerRadius: compact || packaged ? 21 : 24, style: .continuous)
        let height: CGFloat = packaged ? 48 : (compact ? 50 : 56)
        return VStack(spacing: 4) {
            HStack(spacing: 7) {
                Image(systemName: "play.fill").imageScale(.small).accessibilityHidden(true)
                Text(running ? "返回游戏" : "开始游戏")
            }
            .font(compact || packaged ? .headline : .title3.weight(.semibold))
        }
        .multilineTextAlignment(.center)
        .padding(.horizontal, 12)
        .padding(.vertical, 10)
        .frame(maxWidth: packaged ? 190 : .infinity, minHeight: height)
        .background(LinearGradient(colors: [Color(red: 0.10, green: 0.55, blue: 0.97),
                                           Color(red: 0.02, green: 0.41, blue: 0.87)],
                                   startPoint: .top, endPoint: .bottom), in: shape)
        .overlay { shape.strokeBorder(.white.opacity(0.16), lineWidth: 1) }
        .shadow(color: .black.opacity(0.18), radius: 9, y: 5)
        .contentShape(shape)
    }
}

private var checkpointSummary: String {
    let time = CheckpointInfo.savedTime(starduo_launcher_saved_at())
    let place = CheckpointInfo.place(starduo_launcher_saved_location() ?? "")
    return [time, place].filter { !$0.isEmpty }.joined(separator: " · ")
}

private struct ResumeCard: View {
    let short: Bool
    @Environment(\.dynamicTypeSize) private var textSize
    @ScaledMetric(relativeTo: .headline) private var titleSize: CGFloat = 18
    @ScaledMetric(relativeTo: .footnote) private var detailSize: CGFloat = 14

    private struct Palette {
        let start, end, accent: Color

        init(_ artwork: String) {
            switch artwork {
            case "CheckpointMine":
                start = Color(red: 0.23, green: 0.23, blue: 0.33)
                end = Color(red: 0.25, green: 0.21, blue: 0.27)
                accent = Color(red: 1, green: 0.87, blue: 0.61)
            case "CheckpointTown":
                start = Color(red: 0.17, green: 0.27, blue: 0.35)
                end = Color(red: 0.14, green: 0.27, blue: 0.36)
                accent = Color(red: 0.69, green: 0.89, blue: 1)
            default:
                start = Color(red: 0.18, green: 0.35, blue: 0.32)
                end = Color(red: 0.13, green: 0.33, blue: 0.29)
                accent = Color(red: 0.64, green: 0.96, blue: 0.84)
            }
        }
    }

    var body: some View {
        let art = CheckpointInfo.artwork(for: starduo_launcher_saved_location() ?? "")
        let palette = Palette(art)
        let shape = RoundedRectangle(cornerRadius: 22, style: .continuous)
        let side: CGFloat = short ? 44 : 48
        let stacked = textSize >= .xxLarge
        let layout = stacked ? AnyLayout(VStackLayout(alignment: .leading, spacing: 12))
                             : AnyLayout(HStackLayout(spacing: short ? 10 : 15))
        let name = starduo_launcher_saved_farm() ?? "上次进度"
        let details = checkpointSummary
        layout {
            if let image = UIImage(named: art) {
                Image(uiImage: image).renderingMode(.original).resizable().interpolation(.none)
                    .frame(width: side, height: side)
                    .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                    .accessibilityHidden(true)
            }
            VStack(alignment: .leading, spacing: 6) {
                Text(name)
                    .font(.system(size: short ? titleSize - 1 : titleSize, weight: .semibold))
                    .lineLimit(stacked ? 2 : 1).truncationMode(.middle)
                if !details.isEmpty {
                    Text(details)
                        .font(.system(size: short ? detailSize - 1 : detailSize)).monospacedDigit()
                        .foregroundStyle(.white.opacity(0.84))
                        .lineLimit(stacked ? nil : 1).allowsTightening(true).minimumScaleFactor(0.86)
                }
            }
            .multilineTextAlignment(.leading)
            .frame(maxWidth: .infinity, alignment: .leading)
            HStack(spacing: 7) {
                Image(systemName: "play.fill").imageScale(.small)
                Text("继续")
            }
            .font(.callout.weight(.semibold)).foregroundStyle(palette.accent).fixedSize()
        }
        .padding(.leading, 13).padding(.trailing, short ? 14 : 20)
        .padding(.vertical, 12)
        .frame(maxWidth: .infinity, minHeight: short ? 68 : 74)
        .background(LinearGradient(colors: [palette.start, palette.end], startPoint: .topLeading,
                                   endPoint: .bottomTrailing), in: shape)
        .overlay { shape.strokeBorder(palette.accent.opacity(0.3), lineWidth: 1) }
        .shadow(color: .black.opacity(0.15), radius: 12, y: 5)
        .contentShape(shape)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("继续游戏，\(name)，\(details)")
    }
}

private struct ValleyBackground: View {
    let compact: Bool
    private let standalone = starduo_launcher_has_home()

    var body: some View {
        GeometryReader { space in
            let height = space.size.height
            let width = space.size.width
            let dark = Color(red: 0.04, green: 0.12, blue: 0.10)
            let scene = UIImage(named: compact && !standalone ? "ValleyWide" : "ValleyTall")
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
                                ? [.init(color: .clear, location: 0),
                                   .init(color: .white, location: standalone ? 0.55 : 0.4),
                                   .init(color: .clear, location: 0.94)]
                                : [.init(color: .clear, location: 0.39), .init(color: .white, location: 0.82)],
                                           startPoint: .top, endPoint: .bottom)
                        }
                        .offset(y: compact || standalone ? 0 : imageHeight * 0.11)
                        .opacity(standalone ? (compact ? 0.41 : 0.52) : (compact ? 0.32 : 0.45))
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
