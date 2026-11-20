import SwiftUI
import UIKit

struct PcModStartupToggle: View {
    @AppStorage("StarDuo.LoadMods") private var enabled = false
    var body: some View {
        HStack {
            VStack(alignment: .leading, spacing: 2) {
                Text("启用 Mod")
                Text("下次进入游戏时加载 SMAPI 和已勾选的 Mod。")
                    .font(.caption).foregroundStyle(.secondary)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .contentShape(Rectangle())
            .onTapGesture { enabled.toggle() }
            .accessibilityHidden(true)
            Toggle("启用 Mod", isOn: $enabled)
                .labelsHidden()
                .accessibilityHint("下次进入游戏时加载 SMAPI 和已勾选的 Mod。")
                .accessibilityIdentifier("launcher.loadMods")
        }
    }
}

// These rows belong to Switch-specific graphics/network backends. Preserve
// their position in the shared launcher while accurately marking availability.
func pcLauncherSettingAvailable(_ env: String) -> Bool {
    !["DM_OPMODE", "DM_PRESENT_UPSCALE", "DM_LDN", "DM_PRESENT_SNAP",
      "DM_PSO_MTL4", "DM_PSO_PREBUILD", "DM_NVN_ENC_THREAD"].contains(env)
}
func pcLauncherSettingNote(_ env: String) -> String {
    if env == "DM_LDN" { return "PC 联机请使用游戏标题页的“合作”。" }
    return "此选项仅适用于 Switch 运行方式。"
}
func residentText(_ key: String) -> String {
    var bundle = Bundle.main
    if (ProcessInfo.processInfo.environment["DM_LANG"] ?? "zh-Hans").hasPrefix("zh"),
       let path = bundle.path(forResource: "zh-Hans", ofType: "lproj"), let localized = Bundle(path: path) {
        bundle = localized
    }
    return bundle.localizedString(forKey: key, value: key, table: "ResidentMod")
}

struct PcLauncherMods: UIViewControllerRepresentable {
    func makeUIViewController(context: Context) -> UIViewController {
        guard let pointer = starduo_launcher_mods() else { return UIViewController() }
        return Unmanaged<UIViewController>.fromOpaque(pointer).takeUnretainedValue()
    }
    func updateUIViewController(_ controller: UIViewController, context: Context) { }
}

@MainActor @_cdecl("starduo_launcher_show")
public func starDuoLauncherShow(_ owner: UnsafeMutableRawPointer) -> Int32 {
    dmShowLauncher(owner, starduo_launcher_start) ? 1 : 0
}
