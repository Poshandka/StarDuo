import SwiftUI

struct PcKeyboardOptions: View {
    private static let keys = ["DM_KBM", "DM_KBM_HIDE_TOUCH", "DM_ESC_ALT"]
    private static let mouse = ["DM_POINTER_HIDE", "DM_SCROLL_DIRECTION", "DM_SCROLL_GAIN"]
    static func contains(_ setting: Setting) -> Bool {
        keys.contains(setting.env) || mouse.contains(setting.env)
    }

    @ObservedObject var model: LauncherModel
    @AppStorage("Stardew.SwapMouseButtons") private var swapMouse = false
    @State private var showing = false
    @State private var editing = false

    var body: some View {
        Button { showing = true } label: {
            HStack {
                Label("键鼠选项", systemImage: "keyboard")
                Spacer()
                Text(model.values["DM_KBM"] == "0" ? "已关闭" : "已开启")
                    .font(.subheadline).foregroundStyle(.secondary)
            }.contentShape(Rectangle())
        }
        .accessibilityIdentifier("launcher.keyboardOptions")
        .sheet(isPresented: $showing) {
            NavigationStack {
                List {
                    Section("外接键盘") {
                        Button { editing = true } label: {
                            Label("键盘映射", systemImage: "keyboard")
                        }.accessibilityIdentifier("launcher.keyboardMapping")
                        ForEach(model.settings.filter { Self.keys.contains($0.env) }) {
                            SettingRow(s: $0, m: model)
                        }
                    }
                    if UIDevice.current.userInterfaceIdiom == .pad {
                        Section {
                            Toggle("互换鼠标左右键", isOn: $swapMouse)
                            ForEach(model.settings.filter { Self.mouse.contains($0.env) }) {
                                SettingRow(s: $0, m: model)
                            }
                        } header: {
                            Text("鼠标与触控板")
                        } footer: {
                            Text("互换左右键仅作用于游戏画面。副屏和系统菜单保持原来的操作。")
                        }
                    }
                }
                .navigationTitle("键鼠选项")
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    ToolbarItem(placement: .confirmationAction) {
                        Button("完成") { showing = false }.accessibilityIdentifier("keyboard.options.done")
                    }
                }
                .sheet(isPresented: $editing) { KeyboardMappingEditor() }
            }
        }
    }
}

// Use the USB keyboard usages consumed by HostedInputDevices. Entries exchange
// physical sources so an existing action never loses its only key.
struct KeyboardMappingEditor: View {
    @Environment(\.dismiss) private var dismiss
    @AppStorage("Stardew.KeyboardLayout.v1") private var saved = ""
    @State private var physical = [Int:Int]()
    @State private var path = [Int]()
    @State private var confirm = false

    private static let movement = [26,4,22,7]
    private static let actions = [8,6,27,16,9]
    private static let toolbar = Array(30...39) + [45,46]
    private static let names = [26:"向上",4:"向左",22:"向下",7:"向右",
                                8:"菜单",6:"使用工具",27:"交互",16:"地图",9:"任务日志"]
    private static let keys = Array(4...39) + [44,45,46,79,80,81,82]
    private static let other = keys.filter { !movement.contains($0) && !actions.contains($0) && !toolbar.contains($0) }

    private func name(_ code: Int) -> String {
        switch code {
        case 4...29: return String(UnicodeScalar(65 + code - 4)!)
        case 30...39: return String((code - 29) % 10)
        case 44: return "空格"
        case 45: return "−"
        case 46: return "="
        case 79...82: return ["→","←","↓","↑"][code - 79]
        default: return ""
        }
    }

    private func action(_ code: Int) -> String {
        if let index = Self.toolbar.firstIndex(of: code) { return "工具栏第 \(index+1) 格" }
        return Self.names[code] ?? "游戏键 \(name(code))"
    }

    private func load() {
        var result = [Int:Int]()
        for pair in saved.split(separator: ",") {
            let values = pair.split(separator: ":")
            guard values.count == 2, let source = Int(values[0]), let target = Int(values[1]),
                  Self.keys.contains(source), Self.keys.contains(target), result[target] == nil else { return }
            result[target] = source
        }
        guard Set(result.keys) == Set(result.values) else { return }
        physical = result
    }

    private func bind(_ target: Int, to source: Int) {
        guard path.last == target,
              let other = Self.keys.first(where: { (physical[$0] ?? $0) == source }) else { return }
        let previous = physical[target] ?? target
        physical[other] = previous
        physical[target] = source
        saved = Self.keys.compactMap { key -> String? in
            guard let value = physical[key], value != key else { return nil }
            return "\(value):\(key)"
        }.joined(separator: ",")
        path.removeLast()
    }

    private func rows(_ codes: [Int]) -> some View {
        ForEach(codes, id: \.self) { key in
            NavigationLink(value: key) {
                LabeledContent(action(key), value: name(physical[key] ?? key))
            }.accessibilityIdentifier("keyboard.mapping.\(key)")
        }
    }

    var body: some View {
        NavigationStack(path: $path) {
            List {
                Section {
                    rows(Self.movement)
                } header: { Text("移动") } footer: {
                    Text("按游戏默认键位列出。改键会交换两个按键，下次进入游戏时生效。文字输入和系统快捷键保持原样。")
                }
                Section("常用操作") { rows(Self.actions) }
                Section("工具栏") { rows(Self.toolbar) }
                Section { DisclosureGroup("其他按键") { rows(Self.other) } }
                Button("恢复默认键位", role: .destructive) { confirm = true }
            }
            .navigationTitle("键盘映射").navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("完成") { dismiss() }.accessibilityIdentifier("keyboard.mapping.done")
                }
            }

            .navigationDestination(for: Int.self) { target in
                List(Self.keys, id: \.self) { source in
                    Button { bind(target, to: source) } label: {
                        HStack {
                            Text(name(source))
                            Spacer()
                            if (physical[target] ?? target) == source {
                                Image(systemName: "checkmark")
                            } else if let other = Self.keys.first(where: { (physical[$0] ?? $0) == source }) {
                                Text("与\(action(other))互换").foregroundStyle(.secondary).font(.caption)
                            }
                        }
                    }
                }.navigationTitle(action(target))
            }
            .confirmationDialog("恢复默认键位？", isPresented: $confirm, titleVisibility: .visible) {
                Button("恢复默认", role: .destructive) { physical = [:]; saved = "" }
            }
        }.onAppear { load() }
    }
}
