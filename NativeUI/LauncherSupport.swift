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
                Text("启用模组")
                Text("下次进入游戏时加载 SMAPI 和已勾选的模组。")
                    .font(.caption).foregroundStyle(.secondary)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .contentShape(Rectangle())
            .onTapGesture { enabled.toggle() }
            .accessibilityHidden(true)
            Toggle("启用模组", isOn: $enabled)
                .labelsHidden()
                .accessibilityHint("下次进入游戏时加载 SMAPI 和已勾选的模组。")
                .accessibilityIdentifier("launcher.loadMods")
        }
    }
}

// The launcher and its settings use Chinese regardless of the in-game language.
let stardewSettingsLocale = Locale(identifier: "zh-Hans")
private let settingsBundle = Bundle.main.url(forResource: "zh-Hans", withExtension: "lproj")
    .flatMap { Bundle(url: $0) } ?? Bundle.main

func settingsText(_ key: String, table: String = "Companion") -> String {
    settingsBundle.localizedString(forKey: key, value: key, table: table)
}

func saveSettingsText(_ key: String) -> String { settingsText(key, table: "SaveSync") }
func residentText(_ key: String) -> String { settingsText(key, table: "ResidentMod") }

func settingsDate(_ date: Date) -> String {
    date.formatted(Date.FormatStyle(date: .numeric, time: .shortened, locale: stardewSettingsLocale))
}

enum PcModDestination: Identifiable {
    case library, picker
    var id: Self { self }
}

struct PcLauncherMods: UIViewControllerRepresentable {
    let destination: PcModDestination
    func makeUIViewController(context: Context) -> UIViewController {
        guard let pointer = starduo_launcher_mods(destination == .picker ? 1 : 0) else { return UIViewController() }
        return Unmanaged<UIViewController>.fromOpaque(pointer).takeUnretainedValue()
    }
    func updateUIViewController(_ controller: UIViewController, context: Context) { }
}

enum FarmImportStatus {
    case idle, reading, finished(String)
}

struct FarmImportSection: View {
    @ObservedObject var model: CloudSaveModel

    var body: some View {
        Section {
            Button {
                model.selectingFarmFiles = false
                model.choosingFarm = true
            } label: {
                Label("导入农场文件夹", systemImage: "folder.badge.plus")
            }
            .accessibilityIdentifier("save-center.import-farm")
            .disabled(model.busy || model.waitingForPlay)
            Button {
                model.selectingFarmFiles = true
                model.choosingFarm = true
            } label: {
                Label("从存档文件导入", systemImage: "doc.on.doc")
            }
            .accessibilityIdentifier("save-center.import-files")
            .disabled(model.busy || model.waitingForPlay)
            switch model.farmImportStatus {
            case .idle:
                EmptyView()
            case .reading:
                ProgressView("正在读取并校验原版存档…")
                    .accessibilityIdentifier("save-center.import-progress")
            case .finished(let notice):
                Text(notice).font(.callout).accessibilityIdentifier("save-center.import-result")
            }
        } footer: {
            Text("也可以在「文件 → Stardew → Saves」粘贴整个「角色名_数字」文件夹，再到游戏标题页点「加载」。Steam 和 App Store 版过夜存档都支持。只有单独文件时，请同时选择主存档和 SaveGameInfo。存档 ZIP 请先解压。")
        }
    }
}

extension CloudSaveModel {
    func handleFarmSelection(_ selection: Result<[URL], Error>) {
        let urls: [URL]
        do {
            urls = try selection.get()
            guard !urls.isEmpty else { return }
        } catch {
            farmImportStatus = .finished(error.localizedDescription)
            return
        }
        guard !busy, !waitingForPlay else {
            farmImportStatus = .finished("请等当前存档操作完成，再选择农场。")
            return
        }
        guard let path = getenv("DM_SAVE"),
              let version = Bundle.main.object(forInfoDictionaryKey: "DMGameVersion") as? String else {
            farmImportStatus = .finished("当前无法打开本机存档目录。")
            return
        }
        let saves = URL(fileURLWithPath: String(cString: path), isDirectory: true)
        busy = true
        message = "正在导入农场…"
        farmImportStatus = .reading
        let fromFiles = selectingFarmFiles
        Task {
            do {
                let slot = try await Task.detached(priority: .userInitiated) {
                    if fromFiles { return try FarmSaveImport.copy(files: urls, to: saves, gameVersion: version) }
                    return try FarmSaveImport.copy(from: urls[0], to: saves, gameVersion: version)
                }.value
                farmImportStatus = .finished("已导入「\(slot)」。请到游戏标题页点「加载」选择这个农场。")
                busy = false
                refreshCenter()
            } catch {
                busy = false
                refreshStatus()
                farmImportStatus = .finished(error.localizedDescription)
            }
        }
    }
}

@MainActor @_cdecl("starduo_launcher_show")
public func starDuoLauncherShow(_ owner: UnsafeMutableRawPointer) -> Int32 {
    dmShowLauncher(owner, starduo_launcher_start) ? 1 : 0
}
