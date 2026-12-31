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

    private func finish(save: Bool) {
        if save { draft.save() }
        confirmExit = false
        dismiss()
    }

    private var exitButton: some View {
        Button(tab == .touch ? "取消" : "完成") {
            if draft.changed { confirmExit = true }
            else { dismiss() }
        }
        .accessibilityIdentifier(tab == .touch ? "controls.cancel" : "controller.mapping.done")
        .popover(isPresented: $confirmExit, attachmentAnchor: .rect(.bounds),
                 arrowEdge: UIDevice.current.userInterfaceIdiom == .pad
                    ? (tab == .touch ? .trailing : .leading) : .top) {
            VStack(spacing: 0) {
                Text("保存触控布局的更改？")
                    .font(.subheadline.weight(.semibold))
                    .padding(.vertical, 14)
                if tab == .controller {
                    Text("手柄映射已自动保存。")
                        .font(.footnote).foregroundStyle(.secondary).padding(.bottom, 10)
                }
                Divider()
                Button { finish(save: true) } label: {
                    Text("保存布局").fontWeight(.semibold).frame(maxWidth: .infinity, minHeight: 46).contentShape(Rectangle())
                }
                Divider()
                Button(role: .destructive) { finish(save: false) } label: {
                    Text("放弃布局更改").foregroundStyle(.red).frame(maxWidth: .infinity, minHeight: 46).contentShape(Rectangle())
                }
                Divider()
                Button { confirmExit = false } label: {
                    Text("继续编辑").frame(maxWidth: .infinity, minHeight: 46).contentShape(Rectangle())
                }
            }
            .frame(width: 210)
            .multilineTextAlignment(.center)
            .presentationCompactAdaptation(.popover)
        }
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
                        exitButton
                    }
                    ToolbarItem(placement: .confirmationAction) {
                        Button("保存") { finish(save: true) }.accessibilityIdentifier("controls.save")
                    }
                } else {
                    ToolbarItem(placement: .confirmationAction) {
                        exitButton
                    }
                }
            }
        }
        .modifier(ControllerMappingSession(active: tab == .controller))
        .presentationDetents([.large])
        .interactiveDismissDisabled(draft.changed)
    }
}
