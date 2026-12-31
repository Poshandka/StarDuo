import SwiftUI

/// Each key is rendered once, using the same LauncherModel as the original rows.
struct PcSettingGroups: View {
    @ObservedObject var model: LauncherModel
    @Binding var showSecondScreen: Bool
    @Binding var showSecondScreenHost: Bool
    @Binding var showFeedback: Bool
    enum Page: String, Identifiable {
        case display = "画面与帧率", performance = "性能优化", rumble = "手柄震动"
        var id: String { rawValue }
        var icon: String {
            switch self {
            case .display: return "display"
            case .performance: return "speedometer"
            case .rumble: return "gamecontroller"
            }
        }
    }
    @Binding var page: Page?

    private static let display = ["DM_WORLD_BUDGET", "DM_FRAME_CAP", "DM_SHOW_FPS"]
    private static let saving = ["DM_MENU_FPS"]
    private static let scripts = ["DM_EARLY_INTERP"]
    private static let companion = ["DM_ASYNC_READBACK"]
    private static let rumble = ["DM_RUMBLE", "DM_RUMBLE_GAIN"]
    private static let grouped = Set(display + saving + scripts + companion + rumble +
        ["DM_LANG", "DM_KITCHEN_STYLE", "DM_TOUCH_HAPTICS"])

    private func setting(_ key: String) -> Setting? { model.settings.first { $0.env == key } }

    private func summary(_ item: Page) -> String {
        let values = model.values
        switch item {
        case .display:
            let budget = values["DM_WORLD_BUDGET"] ?? "auto"
            let style = ["auto": "稳定优先", "hd": "高清优先", "original": "原始分辨率",
                         "720": "720p", "900": "900p", "1080": "1080p"][budget] ?? "原始分辨率"
            return style + " · " + (values["DM_FRAME_CAP"] ?? "60") + " 帧"
        case .rumble:
            if values["DM_RUMBLE"] == "0" { return "已关闭" }
            let gain = Double(values["DM_RUMBLE_GAIN"] ?? "1") ?? 1
            return String(Int((gain * 100).rounded())) + "%"
        case .performance: return ""
        }
    }

    private func link(_ item: Page) -> some View {
        Button { page = item } label: {
            HStack {
                Label { Text(item.rawValue) } icon: { Image(systemName: item.icon).foregroundStyle(.tint) }
                Spacer(minLength: 6)
                if item != .performance {
                    Text(summary(item)).font(.subheadline).foregroundStyle(.secondary)
                        .multilineTextAlignment(.trailing)
                }
                Image(systemName: "chevron.right").font(.caption.bold())
                    .foregroundStyle(.tertiary).accessibilityHidden(true)
            }.contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityIdentifier("launcher." + item.icon)
    }

    @ViewBuilder private func row(_ key: String, _ icon: String) -> some View {
        if let s = setting(key) { SettingRow(s: s, m: model, launcherIcon: icon) }
    }

    var body: some View {
        Group {
            Section("游戏") {
                row("DM_LANG", "globe")
                link(.display)
                link(.performance)
            }
            Section("操作") {
                row("DM_TOUCH_HAPTICS", "hand.tap")
                if setting("DM_KBM") != nil { PcKeyboardOptions(model: model) }
                if setting("DM_RUMBLE") != nil { link(.rumble) }
                if isStardewCompanion() {
                    if UIDevice.current.userInterfaceIdiom == .phone {
                        Button { showSecondScreen = true } label: {
                            Label(settingsText("Use iPhone as second screen"), systemImage: "rectangle.connected.to.line.below")
                        }.accessibilityIdentifier("launcher.secondScreen")
                    } else {
                        Button { showSecondScreenHost = true } label: {
                            Label(settingsText("iPhone second screen"), systemImage: "iphone")
                        }.accessibilityIdentifier("launcher.secondScreen")
                    }
                }
            }
            Section("其他") {
                Button { showFeedback = true } label: {
                    Label("日志与反馈", systemImage: "doc.text.magnifyingglass")
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .contentShape(Rectangle())
                }
                .accessibilityIdentifier("launcher.feedback")
            }
            // Future settings that aren't grouped yet stay reachable.
            ForEach(model.sections, id: \.self) { section in
                let extra = model.settings.filter {
                    $0.sectionTitle == section && !Self.grouped.contains($0.env) && !PcKeyboardOptions.contains($0)
                }
                if !extra.isEmpty {
                    Section(section) { ForEach(extra) { SettingRow(s: $0, m: model) } }
                }
            }
        }
    }

    // Present one sheet from the launcher, independent of List reuse and scrolling.
    struct Details: View {
        let page: Page
        @ObservedObject var model: LauncherModel
        @Environment(\.dismiss) private var dismiss
        @State private var testing = false

        @ViewBuilder private func rows(_ keys: [String]) -> some View {
            ForEach(keys, id: \.self) { key in
                if let s = model.settings.first(where: { $0.env == key }) { SettingRow(s: s, m: model) }
            }
        }

        @ViewBuilder private func details(_ page: Page) -> some View {
            switch page {
            case .display:
                Section("画面") { rows(PcSettingGroups.display) }
                Section("省电") { rows(PcSettingGroups.saving) }
            case .performance:
                Section("脚本") { rows(PcSettingGroups.scripts) }
                Section("副屏") { rows(PcSettingGroups.companion) }
            case .rumble:
                Section { rows(PcSettingGroups.rumble) }
                Section {
                    Button { testing = true } label: {
                        Label("手柄震动测试", systemImage: "gamecontroller")
                    }.accessibilityIdentifier("launcher.rumbleTest")
                }
            }
        }

        var body: some View {
            NavigationStack {
                List { details(page) }
                    .navigationTitle(page.rawValue)
                    .navigationBarTitleDisplayMode(.inline)
                    .toolbar {
                        ToolbarItem(placement: .cancellationAction) {
                            Button { dismiss() } label: { Label("设置", systemImage: "chevron.left").labelStyle(.titleAndIcon) }
                                .accessibilityIdentifier("launcher.groupBack")
                        }
                    }
                    .sheet(isPresented: $testing) { ControllerHapticsTest() }
            }
        }
    }
}
