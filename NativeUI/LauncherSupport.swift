import SwiftUI
import UIKit
import UniformTypeIdentifiers

private struct PcPackageSource: Decodable {
    let version, build, method, sourceId: String
    let commit: String?
    static let bundled: PcPackageSource? = {
        guard let path = Bundle.main.url(forResource: "StarDuoBuild", withExtension: "json"),
              let data = try? Data(contentsOf: path) else { return nil }
        return try? JSONDecoder().decode(Self.self, from: data)
    }()

    var label: String {
        switch method {
        case "mac-source": return "Mac 源码编译"
        case "windows-offline": return "Windows 离线版"
        case "mac-offline": return "Mac 离线版"
        default: return "未知来源"
        }
    }
}

struct PcBuildDetails: View {
    private func row(_ title: String, _ value: String) -> some View {
        LabeledContent(title) {
            Text(verbatim: value).foregroundStyle(.secondary).multilineTextAlignment(.trailing)
                .textSelection(.enabled)
        }
    }

    var body: some View {
        if let source = PcPackageSource.bundled {
            row("打包版本", "\(source.version) (\(source.build))")
            row("构建方式", source.label)
            if let commit = source.commit { row("源码提交", String(commit.prefix(10))) }
            row("源码指纹", String(source.sourceId.prefix(12)))
        } else {
            row("构建方式", "未记录")
        }
    }
}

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

struct PcModRow: View {
    @AppStorage("StarDuo.LoadMods") private var enabled = false
    let manage: () -> Void

    var body: some View {
        HStack(spacing: 12) {
            Button(action: manage) {
                Label("Mod 管理", systemImage: "puzzlepiece.extension")
                    .frame(maxWidth: .infinity, minHeight: 44, alignment: .leading)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.borderless)
            .accessibilityIdentifier("launcher.mods")
            Toggle("启用 Mod", isOn: $enabled)
                .labelsHidden()
                .fixedSize()
                .accessibilityLabel("启用 Mod")
                .accessibilityHint("下次进入游戏时加载 SMAPI 和已勾选的 Mod。")
                .accessibilityIdentifier("launcher.loadMods")
        }
        // The button already provides the full 44 pt tap target inside the list row.
        .listRowInsets(EdgeInsets(top: 0, leading: 20, bottom: 0, trailing: 20))
        .accessibilityElement(children: .contain)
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

struct PcSteamCloud: UIViewControllerRepresentable {
    func makeUIViewController(context: Context) -> UIViewController {
        Unmanaged<UIViewController>.fromOpaque(sd_cloud_controller()).takeRetainedValue()
    }
    func updateUIViewController(_ controller: UIViewController, context: Context) { }
}

struct PcLauncherMods: UIViewControllerRepresentable {
    var feedback = false
    func makeUIViewController(context: Context) -> UIViewController {
        guard let pointer = starduo_launcher_mods(feedback ? 1 : 0) else { return UIViewController() }
        return Unmanaged<UIViewController>.fromOpaque(pointer).takeUnretainedValue()
    }
    func updateUIViewController(_ controller: UIViewController, context: Context) { }
}

enum FarmImportStatus {
    case idle, choosing, reading, finished(String)
}

struct FarmPickerRequest: Identifiable {
    let id = UUID()
}

struct FarmImportPicker: UIViewControllerRepresentable {
    let completion: ([URL]?) -> Void

    func makeCoordinator() -> Coordinator { Coordinator(completion) }
    func makeUIViewController(context: Context) -> UIDocumentPickerViewController {
        // Read only the two overnight save files under the folder's temporary grant.
        let picker = UIDocumentPickerViewController(forOpeningContentTypes: [.folder], asCopy: false)
        picker.allowsMultipleSelection = false
        picker.delegate = context.coordinator
        starduo_watch_import_picker(picker)
        return picker
    }
    func updateUIViewController(_ controller: UIDocumentPickerViewController, context: Context) {}

    final class Coordinator: NSObject, UIDocumentPickerDelegate {
        let completion: ([URL]?) -> Void
        init(_ completion: @escaping ([URL]?) -> Void) { self.completion = completion }
        func documentPicker(_ controller: UIDocumentPickerViewController, didPickDocumentsAt urls: [URL]) { completion(urls) }
        func documentPickerWasCancelled(_ controller: UIDocumentPickerViewController) { completion(nil) }
    }
}

struct FarmImportSection: View {
    @ObservedObject var model: CloudSaveModel
    @Binding var showSteamCloud: Bool

    var body: some View {
        Section {
            Button { showSteamCloud = true } label: {
                Label("Steam 云存档", systemImage: "icloud")
            }
            .accessibilityIdentifier("launcher.steamCloud")
            .disabled(model.busy || model.waitingForPlay || model.farmPicker != nil ||
                      !starduo_launcher_can_sync() || sd_cloud_active() != 0)
            Button {
                model.chooseFarmFolder()
            } label: {
                Label("导入存档", systemImage: "folder.badge.plus")
            }
            .accessibilityIdentifier("save-center.import-farm")
            .disabled(model.busy || model.waitingForPlay)
            switch model.farmImportStatus {
            case .idle:
                EmptyView()
            case .choosing:
                Text("正在等待选择存档文件夹…")
            case .reading:
                ProgressView("正在读取并校验原版存档…")
                    .accessibilityIdentifier("save-center.import-progress")
            case .finished(let notice):
                Text(notice).font(.callout).fixedSize(horizontal: false, vertical: true)
                    .accessibilityIdentifier("save-center.import-result")
            }
        } footer: {
            Text("请选择「角色名_数字」存档文件夹。ZIP 请先解压。")
        }
    }
}

extension CloudSaveModel {
    private static var missingFarmSelection: String {
        "未收到存档文件夹。请将整个文件夹下载到本机后重试。"
    }

    func chooseFarmFolder() {
        let request = FarmPickerRequest()
        latestFarmPickerID = request.id
        farmImportStatus = .choosing
        farmPicker = request
    }

    func farmPickerClosed() {
        if farmPicker == nil, case .choosing = farmImportStatus { farmImportStatus = .finished(Self.missingFarmSelection) }
    }

    func handleFarmSelection(_ request: FarmPickerRequest, urls: [URL]?) {
        guard latestFarmPickerID == request.id else { return }
        defer { if farmPicker?.id == request.id { farmPicker = nil } }
        guard let urls else {
            latestFarmPickerID = nil
            farmImportStatus = .finished("已取消导入。")
            return
        }
        guard urls.count == 1, let folder = urls.first else {
            farmImportStatus = .finished(Self.missingFarmSelection)
            return
        }
        latestFarmPickerID = nil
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
        let granted = folder.startAccessingSecurityScopedResource()
        Task {
            defer { if granted { folder.stopAccessingSecurityScopedResource() } }
            do {
                let slot = try await Task.detached(priority: .userInitiated) {
                    try FarmSaveImport.copy(from: folder, to: saves, gameVersion: version)
                }.value
                farmImportStatus = .finished("已导入「\(slot)」。请到游戏标题页点「加载」选择这个农场。")
                busy = false
                refreshCenter()
            } catch {
                busy = false
                refreshStatus()
                farmImportStatus = .finished(FarmSaveImport.failureMessage(error, selection: folder))
            }
        }
    }
}

@MainActor @_cdecl("starduo_launcher_show")
public func starDuoLauncherShow(_ owner: UnsafeMutableRawPointer) -> Int32 {
    dmShowLauncher(owner, starduo_launcher_start) ? 1 : 0
}
