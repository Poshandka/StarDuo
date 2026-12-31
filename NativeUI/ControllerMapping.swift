import SwiftUI

// Source indices are stable across updates so existing custom bindings retain their actions.
private let controllerKeys: [(source: String, legends: String)] = [
    ("右面键", "Xbox B · PS ○ · Switch A"),
    ("下面键", "Xbox A · PS × · Switch B"),
    ("上面键", "Xbox Y · PS △ · Switch X"),
    ("左面键", "Xbox X · PS □ · Switch Y"),
    ("左摇杆按下", "LS · L3"),
    ("右摇杆按下", "RS · R3"),
    ("左肩键", "LB · L1 · L"),
    ("右肩键", "RB · R1 · R"),
    ("左扳机", "LT · L2 · ZL"),
    ("右扳机", "RT · R2 · ZR"),
    ("菜单键", "Menu · Options · ＋"),
    ("辅助菜单键", "View · Create · −"),
    ("方向左", ""), ("方向上", ""), ("方向右", ""), ("方向下", "")
]
private let controllerDefaults = controllerKeys.indices.map { Int(starduo_controller_default_target(Int32($0))) }
let stardewPadLegends = controllerKeys.indices.compactMap { starduo_controller_game_label(Int32($0)) }
private let controllerGroups = [
    ("面键", [1, 0, 3, 2]), ("肩键与扳机", [6, 7, 8, 9]),
    ("摇杆按压与菜单", [4, 5, 10, 11]), ("方向键", [12, 13, 14, 15])
]

struct ControllerMappingEditor: View {
    @Environment(\.dismiss) private var dismiss
    @State private var path: [Int] = []

    var body: some View {
        NavigationStack(path: $path) {
            ControllerMappingList(path: $path)
                .navigationTitle("手柄按键映射")
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    ToolbarItem(placement: .confirmationAction) {
                        Button("完成") { dismiss() }.accessibilityIdentifier("controller.mapping.done")
                    }
                }
        }
        .modifier(ControllerMappingSession(active: true))
    }
}

// Keep hardware input suppressed while choosing a target, even when the source list is offscreen.
struct ControllerMappingSession: ViewModifier {
    let active: Bool
    @State private var registered = false

    private func update(_ editing: Bool) {
        guard registered != editing else { return }
        registered = editing
        starduo_controller_editor_visible(editing)
    }

    func body(content: Content) -> some View {
        content
            .foregroundStyle(Color(uiColor: .label))
            .tint(Color(uiColor: .systemBlue))
            .onAppear { update(active) }
            .onChange(of: active) { _, editing in update(editing) }
            .onDisappear { update(false) }
    }
}

struct ControllerMappingList: View {
    @Binding var path: [Int]
    @State private var targets = controllerDefaults
    @State private var deadZone = 18.0
    @State private var confirmingReset = false

    private func refresh() {
        deadZone = Double(starduo_controller_dead_zone())
        targets = controllerKeys.indices.map { Int(starduo_controller_target(Int32($0))) }
    }

    private func targetName(_ index: Int) -> String {
        guard controllerKeys.indices.contains(index) else { return "不绑定" }
        return starduo_controller_game_label(Int32(index)) ?? controllerKeys[index].source
    }

    var body: some View {
        List {
            Section {
                LabeledContent("摇杆死区", value: "\(Int(deadZone))%")
                Slider(value: $deadZone, in: 13...40, step: 1) { Text("摇杆死区") }
                    .onChange(of: deadZone) { _, percent in
                        if Int32(percent) != starduo_controller_dead_zone() {
                            starduo_set_controller_dead_zone(Int32(percent))
                        }
                    }
                    .accessibilityIdentifier("controller.deadZone")
                Button("恢复默认死区") { deadZone = 18 }.disabled(deadZone == 18)
            } footer: {
                Text("仅影响实体手柄。松手后角色仍在移动时，可调大死区。屏幕摇杆的慢走范围保持不变。")
            }
            ForEach(controllerGroups.indices, id: \.self) { group in
                Section {
                    ForEach(controllerGroups[group].1, id: \.self) { source in
                        let key = controllerKeys[source]
                        NavigationLink(value: source) {
                            HStack {
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(key.source)
                                    if !key.legends.isEmpty {
                                        Text(key.legends).font(.caption).foregroundStyle(Color(uiColor: .secondaryLabel))
                                    }
                                }
                                Spacer()
                                Text(targetName(targets[source])).foregroundStyle(Color(uiColor: .secondaryLabel))
                            }
                        }
                        .accessibilityLabel(key.source)
                        .accessibilityValue(targetName(targets[source]))
                        .accessibilityIdentifier("controller.mapping.source.\(source)")
                    }
                } header: {
                    Text(controllerGroups[group].0)
                } footer: {
                    if group == 0 { Text("点选手柄上的键，再选择要触发的游戏按键。设置保存在连接手柄的这台设备上。") }
                }
            }
            Section {
                Button("恢复默认映射", role: .destructive) { confirmingReset = true }
                    .disabled(targets == controllerDefaults)
                    .accessibilityIdentifier("controller.mapping.reset")
            }
        }
        .navigationDestination(for: Int.self) { source in targetList(for: source) }
        .confirmationDialog("恢复所有手柄按键的默认映射？", isPresented: $confirmingReset, titleVisibility: .visible) {
            Button("恢复默认", role: .destructive) { starduo_controller_restore(); refresh() }
            Button("取消", role: .cancel) {}
        }
        .onAppear { refresh() }
    }

    private func targetList(for source: Int) -> some View {
        List {
            ForEach(controllerGroups.indices, id: \.self) { group in
                Section(controllerGroups[group].0) {
                    ForEach(controllerGroups[group].1, id: \.self) { slot in
                        targetButton(controllerDefaults[slot], for: source)
                    }
                }
            }
            Section {
                targetButton(controllerKeys.count, for: source)
            } footer: {
                Text("选择已分配的游戏按键会交换两项映射。")
            }
        }
        .navigationTitle("\(controllerKeys[source].source)的游戏按键")
        .navigationBarTitleDisplayMode(.inline)
    }

    private func targetButton(_ target: Int, for source: Int) -> some View {
        Button {
            guard path.last == source else { return }
            starduo_controller_bind(Int32(source), Int32(target))
            refresh()
            path.removeLast()
        } label: {
            HStack {
                Text(targetName(target)).foregroundStyle(Color(uiColor: .label))
                Spacer()
                if targets[source] == target {
                    Image(systemName: "checkmark").accessibilityLabel("已选")
                } else if target < controllerKeys.count, let other = targets.firstIndex(of: target) {
                    Text("与\(controllerKeys[other].source)互换").font(.caption).foregroundStyle(Color(uiColor: .secondaryLabel))
                }
            }
        }
        .accessibilityIdentifier("controller.mapping.target.\(target)")
    }
}

@MainActor @_cdecl("starduo_controller_mapping_editor")
public func starDuoControllerMappingEditor(_ owner: UnsafeMutableRawPointer) {
    let parent = Unmanaged<UIViewController>.fromOpaque(owner).takeUnretainedValue()
    let sheet = GameHostingController(rootView: ControllerMappingEditor())
    sheet.orientationOwner = parent
    parent.present(sheet, animated: true)
}
