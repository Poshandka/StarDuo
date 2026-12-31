import SwiftUI

// The draft belongs to the sheet. Replacing the preview must never write either orientation.
private struct TouchDraft {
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
    @State private var portrait = DMCompanion.shared().supported
    @State private var draft = TouchDraft()
    @State private var path = [Int]()
    @State private var confirmExit = false

    private func saveAndClose() {
        draft.save()
        dismiss()
    }

    private func close() {
        if draft.changed { confirmExit = true }
        else { dismiss() }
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
                        Button("取消", action: close)
                    }
                    ToolbarItem(placement: .confirmationAction) {
                        Button("保存", action: saveAndClose).accessibilityIdentifier("controls.save")
                    }
                } else {
                    ToolbarItem(placement: .confirmationAction) {
                        Button("完成", action: close).accessibilityIdentifier("controller.mapping.done")
                    }
                }
            }
        }
        .modifier(ControllerMappingSession(active: tab == .controller))
        .presentationDetents([.large])
        .interactiveDismissDisabled(draft.changed)
        .confirmationDialog("保存触控布局的更改？", isPresented: $confirmExit, titleVisibility: .visible) {
            Button("保存布局", action: saveAndClose)
            Button("放弃布局更改", role: .destructive) { dismiss() }
            Button("继续编辑", role: .cancel) {}
        } message: {
            Text("手柄映射已自动保存。")
        }
    }
}
