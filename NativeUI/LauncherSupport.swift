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

struct PcInputMenu: View {
    private enum Editor: Identifiable {
        case touch, keyboard, controller
        var id: Self { self }
    }
    @State private var editor: Editor?

    var body: some View {
        Menu {
            Button { editor = .touch } label: {
                Label("触屏按键布局", systemImage: "hand.tap")
            }.accessibilityIdentifier("launcher.touchControls")
            Button { editor = .keyboard } label: {
                Label(UIDevice.current.userInterfaceIdiom == .pad ? "键盘与鼠标" : "键盘映射", systemImage: "keyboard")
            }.accessibilityIdentifier("launcher.keyboardMapping")
            Button { editor = .controller } label: {
                Label("手柄按键映射", systemImage: "gamecontroller")
            }.accessibilityIdentifier("launcher.controllerMapping")
        } label: {
            HStack {
                Label("按键设置", systemImage: "gamecontroller")
                Spacer()
                Image(systemName: "chevron.up.chevron.down").font(.footnote.weight(.semibold))
                    .foregroundStyle(.secondary).accessibilityHidden(true)
            }.contentShape(Rectangle())
        }
        .menuOrder(.fixed)
        .accessibilityIdentifier("launcher.inputSettings")
        .sheet(item: $editor) { selection in
            switch selection {
            case .touch: TouchControlsEditor()
            case .keyboard: KeyboardMappingEditor()
            case .controller: ControllerMappingEditor()
            }
        }
    }
}

struct PcModStartupToggle: View {
    @AppStorage("StarDuo.LoadMods") private var enabled = false
    private let title = "启用Mod"
    private let hint = "下次进入游戏时加载 SMAPI 和已勾选的 Mod。"
    var body: some View {
        HStack {
            VStack(alignment: .leading, spacing: 2) {
                Text(title)
                Text(hint)
                    .font(.caption).foregroundStyle(.secondary)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .contentShape(Rectangle())
            .onTapGesture { enabled.toggle() }
            .accessibilityHidden(true)
            Toggle(title, isOn: $enabled)
                .labelsHidden()
                .accessibilityHint(hint)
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
    let files: Bool
}

struct FarmImportPicker: UIViewControllerRepresentable {
    let request: FarmPickerRequest
    let completion: ([URL]?) -> Void

    func makeCoordinator() -> Coordinator { Coordinator(completion) }
    func makeUIViewController(context: Context) -> UIDocumentPickerViewController {
        // Individual files are delivered as app-local copies. For a directory
        // only the two farm files need to be copied under its temporary grant.
        let picker = UIDocumentPickerViewController(forOpeningContentTypes: request.files ? [.data] : [.folder],
                                                   asCopy: request.files)
        picker.allowsMultipleSelection = request.files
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

    var body: some View {
        Section {
            Button {
                model.chooseFarm(files: false)
            } label: {
                Label("导入农场文件夹", systemImage: "folder.badge.plus")
            }
            .accessibilityIdentifier("save-center.import-farm")
            .disabled(model.busy || model.waitingForPlay)
            Button {
                model.chooseFarm(files: true)
            } label: {
                Label("从存档文件导入", systemImage: "doc.on.doc")
            }
            .accessibilityIdentifier("save-center.import-files")
            .disabled(model.busy || model.waitingForPlay)
            switch model.farmImportStatus {
            case .idle:
                EmptyView()
            case .choosing:
                Text("正在等待「文件」返回所选存档…")
            case .reading:
                ProgressView("正在读取并校验原版存档…")
                    .accessibilityIdentifier("save-center.import-progress")
            case .finished(let notice):
                Text(notice).font(.callout).fixedSize(horizontal: false, vertical: true)
                    .accessibilityIdentifier("save-center.import-result")
            }
        } footer: {
            Text("也可以在「文件 → Stardew → Saves」粘贴整个「角色名_数字」文件夹，再到游戏标题页点「加载」。Steam 和 App Store 版过夜存档都支持。只有单独文件时，请同时选择主存档和 SaveGameInfo。存档 ZIP 请先解压。")
        }
    }
}

extension CloudSaveModel {
    private static var missingFarmSelection: String {
        "文件窗口已关闭，Stardew 没有收到所选存档。可先将存档下载到本机再选，或把整个角色文件夹粘贴到「Stardew → Saves」。"
    }

    func chooseFarm(files: Bool) {
        let request = FarmPickerRequest(files: files)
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
            farmImportStatus = .finished("文件窗口已取消，本次没有导入存档。")
            return
        }
        guard let first = urls.first else {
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
        let granted = !request.files && first.startAccessingSecurityScopedResource()
        Task {
            defer { if granted { first.stopAccessingSecurityScopedResource() } }
            do {
                let slot = try await Task.detached(priority: .userInitiated) {
                    if request.files { return try FarmSaveImport.copy(files: urls, to: saves, gameVersion: version) }
                    return try FarmSaveImport.copy(from: first, to: saves, gameVersion: version)
                }.value
                farmImportStatus = .finished("已导入「\(slot)」。请到游戏标题页点「加载」选择这个农场。")
                busy = false
                refreshCenter()
            } catch {
                busy = false
                refreshStatus()
                farmImportStatus = .finished(FarmSaveImport.failureMessage(error, selection: first))
            }
        }
    }
}

@MainActor @_cdecl("starduo_launcher_show")
public func starDuoLauncherShow(_ owner: UnsafeMutableRawPointer) -> Int32 {
    dmShowLauncher(owner, starduo_launcher_start) ? 1 : 0
}
