import SwiftUI

// The draft belongs to the sheet. Replacing the preview must never write either orientation.
struct TouchDraft {
    let originalPortrait = TouchControlProfile.load(true)
    let originalLandscape = TouchControlProfile.load(false)
    var portrait: TouchControlProfile
    var landscape: TouchControlProfile

    init() {
        portrait = originalPortrait
        landscape = originalLandscape
    }

    var changed: Bool { portrait != originalPortrait || landscape != originalLandscape }

    func save() {
        if portrait != originalPortrait { portrait.save(true) }
        if landscape != originalLandscape { landscape.save(false) }
    }
}

struct PcInputSettings: View {
    private enum Tab { case touch, controller }
    @Environment(\.dismiss) private var dismiss
    @State private var tab = Tab.touch
    @State private var portrait = TouchLayoutForm.initialPortrait
    @State private var draft = TouchDraft()
    @State private var path = [Int]()
    @State private var confirmExit = false

    private func finish(save: Bool) {
        if save { draft.save() }
        confirmExit = false
        dismiss()
    }

    var body: some View {
        NavigationStack(path: $path) {
            Group {
                switch tab {
                case .touch:
                    TouchLayoutForm(portrait: $portrait, portraitProfile: $draft.portrait,
                                    landscapeProfile: $draft.landscape)
                case .controller:
                    ControllerMappingList(path: $path)
                }
            }
            .navigationTitle("按键设置")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .principal) {
                    Picker("按键设置", selection: $tab) {
                        Text("触控布局").tag(Tab.touch)
                        Text("手柄映射").tag(Tab.controller)
                    }
                    .pickerStyle(.segmented)
                    .frame(width: 190)
                    .accessibilityIdentifier("controls.tabs")
                }
                if tab == .touch {
                    ToolbarItem(placement: .cancellationAction) {
                        Button("取消") { finish(save: false) }
                            .accessibilityIdentifier("controls.cancel")
                    }
                    ToolbarItem(placement: .confirmationAction) {
                        Button("保存") { finish(save: true) }.accessibilityIdentifier("controls.save")
                    }
                } else {
                    ToolbarItem(placement: .confirmationAction) {
                        Button("完成") {
                            if draft.changed { confirmExit = true }
                            else { dismiss() }
                        }
                        .accessibilityIdentifier("controller.mapping.done")
                        .confirmationDialog("保存触控布局的更改？", isPresented: $confirmExit, titleVisibility: .visible) {
                            Button("保存布局") { finish(save: true) }
                            Button("放弃布局更改", role: .destructive) { finish(save: false) }
                            Button("继续编辑", role: .cancel) { }
                        } message: {
                            Text("手柄映射已自动保存。")
                        }
                    }
                }
            }
        }
        .modifier(ControllerMappingSession(active: tab == .controller))
        .presentationDetents([.large])
        .modifier(LayoutDismissGuard(changed: draft.changed) { finish(save: false) })
    }
}

// The launcher sheet and the in-game editor have different ways of closing.
struct LayoutDismissGuard: ViewModifier {
    let changed: Bool
    let onDiscard: () -> Void
    @State private var confirmDiscard = false

    func body(content: Content) -> some View {
        content
            .interactiveDismissDisabled(changed)
            .background {
                if changed && !confirmDiscard {
                    OutsideLayoutTap { confirmDiscard = true }
                        .ignoresSafeArea()
                        .allowsHitTesting(false)
                }
            }
            .alert("放弃布局更改？", isPresented: $confirmDiscard) {
                Button("继续编辑", role: .cancel) { }
                Button("放弃布局更改", role: .destructive, action: onDiscard)
            } message: {
                Text("未保存的触控布局将恢复到本次打开前的状态。")
            }
    }
}

// Some iPad sheets reject a backdrop tap without sending a dismissal attempt.
// Observe taps in this sheet's own window only while a draft needs protection.
private struct OutsideLayoutTap: UIViewRepresentable {
    let action: () -> Void

    func makeUIView(context: Context) -> Observer { Observer() }

    func updateUIView(_ view: Observer, context: Context) {
        view.action = action
    }

    final class Observer: UIView, UIGestureRecognizerDelegate {
        var action: (() -> Void)?
        private lazy var tap: UITapGestureRecognizer = {
            let tap = UITapGestureRecognizer(target: self, action: #selector(didTap))
            tap.cancelsTouchesInView = false
            tap.delegate = self
            return tap
        }()

        override func didMoveToWindow() {
            super.didMoveToWindow()
            tap.view?.removeGestureRecognizer(tap)
            window?.addGestureRecognizer(tap)
        }

        func gestureRecognizer(_ gestureRecognizer: UIGestureRecognizer, shouldReceive touch: UITouch) -> Bool {
            !bounds.isEmpty && !bounds.contains(touch.location(in: self))
        }

        func gestureRecognizer(_ gestureRecognizer: UIGestureRecognizer,
                               shouldRecognizeSimultaneouslyWith other: UIGestureRecognizer) -> Bool { true }

        @objc private func didTap() { action?() }
    }
}
