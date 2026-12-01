import SwiftUI
import UIKit

struct PcLauncherLayout<Header: View, Rows: View>: View {
    let settingsDisabled: Bool
    @ViewBuilder let header: (Bool) -> Header
    @ViewBuilder let rows: () -> Rows

    var body: some View {
        GeometryReader { geometry in
            if geometry.size.height > geometry.size.width && geometry.size.width < 700 {
                List {
                    Section {
                        header(true)
                            .frame(maxWidth: .infinity)
                            .listRowBackground(Color.clear)
                            .listRowInsets(EdgeInsets(top: 8, leading: 12, bottom: 4, trailing: 12))
                    }
                    Group { rows() }.disabled(settingsDisabled)
                }
                .listStyle(.insetGrouped)
                .contentMargins(.horizontal, 12, for: .scrollContent)
            } else {
                HStack(spacing: 0) {
                    ScrollView {
                        header(false).padding(16)
                            .frame(maxWidth: .infinity, minHeight: geometry.size.height)
                    }
                    .frame(width: geometry.size.width / 3)
                    List { rows() }
                        .listStyle(.insetGrouped)
                        .contentMargins(.horizontal, 12, for: .scrollContent)
                        .disabled(settingsDisabled)
                }
            }
        }
    }
}

struct PcPhonePerformancePreset: View {
    @AppStorage("Stardew.Phone1080p") private var enabled = false

    var body: some View {
        Section {
            Picker("游戏渲染", selection: $enabled) {
                Text("原分辨率").tag(false).accessibilityIdentifier("performance.native")
                Text("流畅").tag(true).accessibilityIdentifier("performance.smooth")
            }
            .pickerStyle(.segmented)
            .accessibilityIdentifier("performance.phoneResolution")
        } header: {
            Text("游戏渲染")
        } footer: {
            Text("流畅档按屏幕比例渲染，最高 1920 × 1080。选择会保存在本机，下次进入游戏时生效。")
        }
    }
}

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
