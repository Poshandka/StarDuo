import SwiftUI

struct TouchLayoutForm: View {
    static var supportsPortrait: Bool { PcRemoteDisplay.gameMask.contains(.portrait) }
    static var initialPortrait: Bool {
        guard supportsPortrait else { return false }
        let scene = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
            .first { $0.activationState == .foregroundActive && $0.keyWindow != nil }
        guard let size = scene?.keyWindow?.bounds.size else { return true }
        return size.height > size.width
    }

    @Binding var portrait: Bool
    @Binding var portraitProfile: TouchControlProfile
    @Binding var landscapeProfile: TouchControlProfile
    private var profile: Binding<TouchControlProfile> { portrait ? $portraitProfile : $landscapeProfile }

    private var walkRadius: Binding<Double> {
        Binding(get: {
            let current = profile.wrappedValue
            return current.slowWalkRadius ?? dm_touch_controls_default_walk_radius(current.deadZone)
        }, set: { profile.wrappedValue.slowWalkRadius = $0 })
    }

    var body: some View {
        GeometryReader { space in
            // Keep the full preview in nearly square iPad sheets, even as the toolbar resizes.
            let wide = space.size.width >= 540 && space.size.width > space.size.height * 1.2
            let width = max(1, space.size.width - 32)
            let canvasWidth = wide ? width * 0.56 : width
            let height = min(canvasWidth * (portrait ? 0.88 : 0.48),
                             max(128, space.size.height - (wide ? 99 : 228)))
            let layout = wide ? AnyLayout(HStackLayout(alignment: .top, spacing: 16))
                              : AnyLayout(VStackLayout(spacing: 0))
            // A single pan surface spans the preview, its margins and the settings.
            ScrollView {
                layout {
                    VStack(spacing: 10) {
                        if Self.supportsPortrait {
                            Picker(settingsText("Layout"), selection: $portrait) {
                                Text(settingsText("Landscape")).tag(false)
                                Text(settingsText("Portrait controls")).tag(true)
                            }
                            .pickerStyle(.segmented)
                            .accessibilityIdentifier("controls.orientation")
                        }
                        TouchCanvas(portrait: portrait, profile: profile, height: height)
                            .id(portrait)
                    }
                    .frame(width: canvasWidth)
                    VStack(spacing: 16) {
                        visibility
                        metrics("按键外观", icon: "circle.grid.2x2") {
                            slider("Button size", profile.scale, 0.65...1.35)
                            slider("Button opacity", profile.opacity, 0.25...1)
                        }
                        metrics("摇杆", icon: "l.joystick") {
                            slider("Stick dead zone", profile.deadZone, 0...0.3)
                            if dm_touch_controls_default_walk_radius(profile.wrappedValue.deadZone) > 0 {
                                slider("Slow walk range", walkRadius, TouchControlProfile.slowWalkRange)
                                Text(settingsText("A larger range makes you push the left stick farther to run."))
                                    .font(.footnote).foregroundStyle(.secondary)
                            }
                        }
                        Button(settingsText("Reset this layout")) { profile.wrappedValue = TouchControlProfile() }
                            .frame(minHeight: 44)
                    }
                    .padding(.bottom, 16)
                    .frame(maxWidth: .infinity)
                }
                .padding(.horizontal, 16)
                .padding(.top, 8)
                .frame(minHeight: space.size.height, alignment: .top)
                .contentShape(Rectangle())
            }
            .accessibilityIdentifier("controls.scroll")
        }
    }

    // Use the printed Xbox legends, independent of physical controller remaps.
    private static let controls = [
        "leftStick", "rightStick", "LS", "RS",
        "A", "B", "X", "Y",
        "up", "down", "left", "right",
        "LT", "LB", "RT", "RB",
        "View", "Menu", "layout"
    ]
    private static let labels = [
        "leftStick": "左摇杆", "rightStick": "右摇杆", "layout": "设置",
        "up": "上", "down": "下", "left": "左", "right": "右"
    ]

    private var visibility: some View {
        let hidden = profile.wrappedValue.effectiveHiddenControls
        return metrics("按键显示", icon: "eye") {
            HStack {
                Text("点按切换").foregroundStyle(.secondary)
                Spacer()
                Button("恢复默认显示") { profile.wrappedValue.hiddenControls = nil }
                    .disabled(hidden == TouchControlProfile.defaultHiddenControls)
                    .accessibilityIdentifier("controls.defaultVisibility")
                Button("全部显示") { profile.wrappedValue.hiddenControls = [] }
                    .disabled(hidden.isEmpty)
                    .accessibilityIdentifier("controls.showAll")
            }.font(.footnote)
            LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 6), count: 4), spacing: 6) {
                ForEach(Self.controls, id: \.self) { id in
                    let visible = !hidden.contains(id)
                    let name = Self.labels[id] ?? id
                    Button {
                        profile.wrappedValue.setVisible(!visible, id: id)
                    } label: {
                        HStack(spacing: 4) {
                            Image(systemName: visible ? "checkmark.circle.fill" : "eye.slash")
                                .foregroundStyle(visible ? Color.accentColor : .secondary)
                            Text(name).fontWeight(.medium)
                        }
                        .font(.subheadline).lineLimit(1).minimumScaleFactor(0.65)
                        .foregroundStyle(visible ? Color.primary : .secondary)
                        .frame(maxWidth: .infinity, minHeight: 44)
                        .background(visible ? Color.accentColor.opacity(0.10) : Color.secondary.opacity(0.08),
                                    in: RoundedRectangle(cornerRadius: 10))
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel(name)
                    .accessibilityValue(visible ? "显示" : "隐藏")
                    .accessibilityIdentifier("controls.visible." + id)
                }
            }
            if hidden.contains("layout") {
                Text("隐藏设置键后，可从启动页的「按键设置」恢复。")
                    .font(.footnote).foregroundStyle(.secondary)
            }
        }
    }

    private func metrics(_ title: String, icon: String, @ViewBuilder rows: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            Label(title, systemImage: icon).font(.subheadline.weight(.semibold)).foregroundStyle(.secondary)
            rows()
        }
        .padding(14)
        .background(Color(uiColor: .tertiarySystemGroupedBackground), in: RoundedRectangle(cornerRadius: 16))
    }

    private func slider(_ key: String, _ value: Binding<Double>, _ range: ClosedRange<Double>) -> some View {
        VStack(spacing: 3) {
            HStack {
                Text(settingsText(key))
                Spacer()
                Text("\(Int((value.wrappedValue * 100).rounded()))%")
                    .monospacedDigit().foregroundStyle(.secondary)
            }
            Slider(value: value, in: range, step: 0.01).accessibilityLabel(Text(settingsText(key)))
        }
    }
}

private struct ControlGroup: Identifiable, Equatable {
    let id: String
    let title: String
    let frame: CGRect
    let canvasSize: CGSize
    let initial: TouchControlOffset
}

private struct TouchCanvas: View {
    let portrait: Bool
    @Binding var profile: TouchControlProfile
    let height: CGFloat
    @State private var groups: [ControlGroup] = []
    @State private var selected: String?
    @State private var origin: TouchControlOffset?
    @Namespace private var canvas

    var body: some View {
        VStack(spacing: 0) {
            GeometryReader { space in
                ZStack(alignment: .topLeading) {
                    PadPreview(portrait: portrait, profile: profile, groups: $groups)
                        .allowsHitTesting(false).accessibilityHidden(true)
                    ForEach(groups) { group in
                        handle(group, size: group.canvasSize)
                    }
                }
                .coordinateSpace(name: canvas)
                .background(Color(red: 0.10, green: 0.19, blue: 0.19))
                .clipShape(RoundedRectangle(cornerRadius: 16))
            }
            .frame(height: height)
            .onChange(of: groups) { _, rows in
                if let selected, !rows.contains(where: { $0.id == selected }) {
                    self.selected = nil
                    origin = nil
                }
            }
            HStack {
                Menu {
                    ForEach(groups) { group in
                        Button(group.title) { selected = group.id }
                    }
                } label: {
                    Label(groups.first { $0.id == selected }?.title ?? "选择按键", systemImage: "scope")
                        .font(.subheadline.weight(.medium))
                        .frame(minHeight: 44)
                }
                .accessibilityIdentifier("controls.select")
                Spacer()
                if let selected {
                    Button("复位") { profile.offsets[selected] = nil }
                        .frame(minWidth: 44, minHeight: 44)
                        .disabled(profile.offsets[selected] == nil)
                        .accessibilityIdentifier("controls.resetSelected")
                    Button("完成") { self.selected = nil }
                        .frame(minWidth: 44, minHeight: 44)
                        .accessibilityIdentifier("controls.deselect")
                } else {
                    Text("拖动按键调整位置").font(.footnote).foregroundStyle(.secondary)
                }
            }
            .font(.subheadline)
            .padding(.horizontal, 4)
        }
    }

    private func handle(_ group: ControlGroup, size: CGSize) -> some View {
        let active = group.id == selected
        let rect = group.frame
        return RoundedRectangle(cornerRadius: 12)
            .strokeBorder(Color.mint, lineWidth: active ? 2 : 0)
            .frame(width: rect.width + 8, height: rect.height + 8)
            .opacity(active ? 1 : 0)
            .frame(minWidth: 40, minHeight: 40)
            .contentShape(Rectangle())
            .highPriorityGesture(DragGesture(minimumDistance: 0, coordinateSpace: .named(canvas))
                .onChanged { gesture in
                    if origin == nil {
                        selected = group.id
                        origin = profile.offsets[group.id] ?? group.initial
                    }
                    guard let origin, size.width > 0, size.height > 0,
                          gesture.translation != .zero else { return }
                    profile.offsets[group.id] = TouchControlOffset(
                        x: origin.x + gesture.translation.width / size.width,
                        y: origin.y + gesture.translation.height / size.height)
                    profile.validate()
                }
                .onEnded { _ in origin = nil })
            .accessibilityElement()
            .accessibilityLabel(group.title)
            .accessibilityIdentifier("controls.handle." + group.id)
            .accessibilityAddTraits(active ? [.isButton, .isSelected] : .isButton)
            .accessibilityAction { selected = group.id }
            .position(x: rect.midX, y: rect.midY)
            .zIndex(active ? 1 : 0)
    }
}

// Measure the native artwork after layout, including rotation and changes to the button scale.
private struct PadPreview: UIViewRepresentable {
    let portrait: Bool
    let profile: TouchControlProfile
    @Binding var groups: [ControlGroup]

    func makeUIView(context: Context) -> Canvas {
        Canvas(portrait: portrait)
    }

    func updateUIView(_ view: Canvas, context: Context) {
        view.onLayout = { groups = $0 }
        dm_touch_controls_configure(view.pad, profile.dictionary, portrait)
        view.requestMeasurement()
    }

    // A rotation or a segmented-control transition can resize the preview after
    // updateUIView. Read the paths only when UIKit lays out the final bounds.
    final class Canvas: UIView {
        let pad: UIView
        private let portrait: Bool
        var onLayout: (([ControlGroup]) -> Void)?
        private var measured: [ControlGroup] = []
        private var pending = false

        init(portrait: Bool) {
            self.portrait = portrait
            pad = dm_touch_controls_preview(portrait)
            super.init(frame: .zero)
            clipsToBounds = true
            addSubview(pad)
        }

        required init?(coder: NSCoder) { nil }

        override func layoutSubviews() {
            super.layoutSubviews()
            // Size the native pad in game points. Portrait uses the bottom half
            // of a full-height canvas, including for saved vertical offsets.
            let size = window?.windowScene?.keyWindow?.bounds.size ?? bounds.size
            let short = min(size.width, size.height), long = max(size.width, size.height)
            guard short > 0, !bounds.isEmpty else { return }
            let game = portrait ? CGSize(width: short, height: long) : CGSize(width: long, height: short)
            let pane = portrait ? ceil(game.height / 2) : game.height
            let scale = min(bounds.width / game.width, bounds.height / pane)
            pad.bounds = CGRect(origin: .zero, size: game)
            pad.transform = CGAffineTransform(scaleX: scale, y: scale)
            pad.center = CGPoint(x: bounds.midX, y: bounds.midY - (game.height - pane) * scale / 2)
            requestMeasurement()
        }

        // The child lays out after its parent. Coalesce drag updates and read its
        // finished paths, including changes that don't resize the canvas.
        func requestMeasurement() {
            guard !pending else { return }
            pending = true
            DispatchQueue.main.async { [weak self] in self?.measure() }
        }

        private func measure() {
            pending = false
            guard !pad.bounds.isEmpty else { return }
            pad.layoutIfNeeded()
            let rows = dm_touch_controls_handles(pad) as? [[String: Any]] ?? []
            let next = rows.compactMap { row -> ControlGroup? in
                guard let id = row["id"] as? String, let title = row["title"] as? String,
                      let box = row["frame"] as? NSValue else { return nil }
                return ControlGroup(id: id, title: title, frame: pad.convert(box.cgRectValue, to: self),
                                    canvasSize: pad.frame.size,
                                    initial: TouchControlOffset(x: row["defaultX"] as? Double ?? 0,
                                                                y: row["defaultY"] as? Double ?? 0))
            }
            guard measured != next else { return }
            measured = next
            onLayout?(next)
        }
    }
}
