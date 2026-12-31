import SwiftUI

struct TouchLayoutForm: View {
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
                        if DMCompanion.shared().supported {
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
    let defaultY: Double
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
                        handle(group, size: space.size)
                    }
                }
                .coordinateSpace(name: canvas)
                .background(Color(red: 0.10, green: 0.19, blue: 0.19))
                .clipShape(RoundedRectangle(cornerRadius: 16))
            }
            .frame(height: height)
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
                        origin = profile.offsets[group.id] ?? TouchControlOffset(y: group.defaultY)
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
        var onLayout: (([ControlGroup]) -> Void)?
        private var measured: [ControlGroup] = []
        private var pending = false

        init(portrait: Bool) {
            pad = dm_touch_controls_preview(portrait)
            super.init(frame: .zero)
            addSubview(pad)
        }

        required init?(coder: NSCoder) { nil }

        override func layoutSubviews() {
            super.layoutSubviews()
            pad.frame = bounds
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
                return ControlGroup(id: id, title: title, frame: box.cgRectValue, defaultY: row["defaultY"] as? Double ?? 0)
            }
            guard measured != next else { return }
            measured = next
            onLayout?(next)
        }
    }
}
