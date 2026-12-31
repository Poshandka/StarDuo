import SwiftUI
import AppKit
import CryptoKit
import UniformTypeIdentifiers

private let files = FileManager.default
private let prefs = UserDefaults.standard
private let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as! String
enum Product: String, CaseIterable {
    case ipa, mac
    var title: String {
        switch self {
        case .ipa: return "完整 IPA"
        case .mac: return "Mac 桌面版"
        }
    }
    var note: String {
        switch self {
        case .ipa: return "适用于 iPhone 和 iPad，安装前需自行签名"
        case .mac: return "生成 Mac 版 ZIP，解压后打开 Stardew.app"
        }
    }
}

struct Game {
    let directory: URL
    let valid: Bool

    static func find(_ selected: URL) -> Game? {
        let path = selected.resolvingSymlinksInPath()
        var locations = ["MacOS", "Contents/MacOS", ""].map { path.appendingPathComponent($0) }
        if let entries = try? files.contentsOfDirectory(at: path, includingPropertiesForKeys: nil,
                                                         options: .skipsHiddenFiles) {
            locations += entries.filter { $0.pathExtension == "app" }.sorted { $0.path < $1.path }
                .map { $0.appendingPathComponent("Contents/MacOS") }
        }
        for target in locations {
            let dll = target.appendingPathComponent("Stardew Valley.dll")
            let contents = target.deletingLastPathComponent()
            guard files.fileExists(atPath: contents.appendingPathComponent("Resources/Content/Maps/Farm.xnb").path),
                  let data = try? Data(contentsOf: dll, options: .mappedIfSafe) else { continue }
            let actual = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
            return Game(directory: contents, valid: actual == Bundle.main.object(forInfoDictionaryKey: "SteamSHA256") as? String)
        }
        return nil
    }
}

@MainActor
final class Builder: ObservableObject {
    @Published var game: URL?
    @Published var valid = false
    @Published private var verifyingGame = false
    @Published var gameNote = "支持游戏文件夹、.app 或 Contents"
    @Published var destination = URL(fileURLWithPath: prefs.string(forKey: "Destination")
        ?? files.urls(for: .downloadsDirectory, in: .userDomainMask)[0].path)
    @Published var cache = URL(fileURLWithPath: prefs.string(forKey: "Cache")
        ?? files.urls(for: .cachesDirectory, in: .userDomainMask)[0].appendingPathComponent("StarDuoBuilder").path)
    @Published var product = Product.ipa
    private var textureCount = 0
    private var contentError: String?
    @Published var running = false
    @Published var cancelling = false
    @Published var message = ""
    @Published var details = ""
    @Published var failed = false
    @Published var result: URL?
    @Published var start = Date()
    var current: Process?

    private let kit = OfflineKit()
    private var toolRoot: URL?
    @Published private(set) var automaticFrameworks = prefs.stringArray(forKey: "BundledModKeys") == nil
    @Published private(set) var manualFrameworks = Set(prefs.stringArray(forKey: "BundledModKeys") ?? [])
    @Published var saveRoot: URL = {
        let xdg = ProcessInfo.processInfo.environment["XDG_CONFIG_HOME"] ?? ""
        let config = xdg.hasPrefix("/") ? URL(fileURLWithPath: xdg) :
            files.homeDirectoryForCurrentUser.appendingPathComponent(".config")
        return config.appendingPathComponent("StardewValley/Saves")
    }()
    @Published var saveRows: [PCMod] = []
    @Published var saveSelected = ModSelection()
    @Published var pcRows: [PCMod] = []
    @Published var pcIssues: [PCIssue] = []
    private var allMods = true
    private var deselectedMods = Set<String>()
    private var allSaves = true
    private struct Inventory: Decodable { let mods, saves: [PCMod]; let issues: [PCIssue] }
    @Published var pcSelected = ModSelection()
    @Published var pcProblem = ""
    private var gameDirectory: URL?
    @Published var environment: EnvironmentCheck?
    @Published var updateStatus = ""
    @Published var checking = false
    @Published var preparing = false
    private var scan: Task<Void, Never>?
    private var probe: Process?
    private var revision = 0

    var selected: Set<String> {
        automaticFrameworks ? pcSelected.frameworks(in: pcRows) : manualFrameworks
    }
    var keys: String { FrameworkChoice.keys(selected) }
    var frameworkSummary: String {
        let names = FrameworkChoice.allCases.filter { selected.contains($0.rawValue) }.map(\.title)
        let mode = automaticFrameworks ? "自动匹配" : "手动选择"
        return mode + (names.isEmpty ? (automaticFrameworks ? "" : " · 不带入") : " · " + names.joined(separator: "、"))
    }
    var frameworkCount: String {
        let mode = automaticFrameworks ? "自动匹配" : "手动选择"
        return selected.isEmpty ? (automaticFrameworks ? mode : "手动选择 · 不带入") :
            mode + " " + String(selected.count) + " 个"
    }

    var blockedMods: Int { pcRows.filter { $0.blocked && $0.skipped != true }.count }
    var blockedSaves: Int { saveRows.filter { $0.blocked && $0.skipped != true }.count }
    var canBuild: Bool {
        valid && !checking && !running && game != nil && pcProblem.isEmpty &&
            environment?.manual == nil && environment?.ready == true
    }

    enum Destination { case game, environment, mods, saves, rescan }
    struct Notice {
        let text: String
        let icon: String
        let action: Destination?
        init(_ text: String, _ icon: String = "", _ action: Destination? = nil) {
            self.text = text
            self.icon = icon
            self.action = action
        }
    }

    var notice: Notice {
        if checking || preparing { return Notice(environmentText) }
        if running { return Notice(cancelling ? "正在停止…" : "正在打包…") }
        if let report = environment, !report.ready || report.manual != nil {
            let text = report.manual != nil ? report.summary :
                report.missing.contains { $0.id == "error" } ? "环境检测失败，请查看详情" : "缺少必要组件，请先补齐"
            return Notice(text, "stop", .environment)
        }
        if !valid || game == nil {
            if verifyingGame { return Notice(gameNote) }
            return Notice(game == nil ? "请选择游戏目录" : "请更改游戏目录", "attention", .game)
        }
        if !pcProblem.isEmpty { return Notice("扫描失败，点击重新扫描", "stop", .rescan) }
        guard canBuild else { return Notice(environmentText, "attention", .environment) }
        let mods = blockedMods, saves = blockedSaves
        if mods > 0 || saves > 0 {
            var items: [String] = []
            if mods > 0 { items.append(String(mods) + " 个 Mod") }
            if saves > 0 { items.append(String(saves) + " 个存档") }
            return Notice("可以打包，将跳过 " + items.joined(separator: "、"), "attention", mods > 0 ? .mods : .saves)
        }
        return Notice("可以打包", "check")
    }

    var environmentText: String {
        if preparing { return cancelling ? "正在停止…" : "正在补齐依赖…" }
        if checking { return toolRoot == nil ? "正在准备打包工具…" : "正在检测环境…" }
        return environment?.summary ?? "未完成检测"
    }

    func close() {
        endProbe()
        kit.close()
        toolRoot = nil
    }

    func configureFrameworks(automatic: Bool, choices: Set<String>) {
        guard !running, automatic != automaticFrameworks || (!automatic && choices != manualFrameworks) else { return }
        automaticFrameworks = automatic
        manualFrameworks = choices
        if automatic { prefs.removeObject(forKey: "BundledModKeys") }
        else { prefs.set(choices.sorted(), forKey: "BundledModKeys") }
        clear()
        refresh(restore: true)
    }

    private func endProbe() {
        revision += 1
        scan?.cancel()
        if let probe, probe.isRunning { probe.terminate() }
        probe = nil
        checking = false
    }

    func refresh(onlyEnvironment: Bool = false, restore: Bool = false, afterRepair: (() -> Void)? = nil) {
        guard !running else { return }
        endProbe()
        environment = nil
        checking = true
        let token = revision
        scan = Task {
            do {
                try await Task.sleep(for: .milliseconds(240))
                try checkCache()
                if !onlyEnvironment, let directory = gameDirectory, valid {
                    let previous = pcRows
                    try await inspectMods(directory, token)
                    guard token == revision else { return }
                    if pcProblem.isEmpty && (restore || afterRepair != nil) {
                        pcSelected.restoreDependencies(previous: previous, rows: pcRows, deselected: deselectedMods)
                    }
                }
                // Probe the concrete selection after resolving local dependencies.
                let report = try await inspect(prepare: false)
                if token == revision {
                    environment = report
                    if valid && pcProblem.isEmpty { afterRepair?() }
                }
            } catch {
                if token == self.revision {
                    self.environment = self.failure(error)
                }
            }
            if token == self.revision { self.checking = false; self.probe = nil }
        }
    }

    private func inspectMods(_ directory: URL, _ token: Int) async throws {
        let tool = try await runtime()
        try Task.checkCancellation()
        let approvals = pcSelected.keys.filter { $0.contains(":") }
        let (task, pipe) = try command(tool, ["--scan-pc", directory.path, product.rawValue, automaticFrameworks ? "auto" : keys, saveRoot.path] + approvals)
        probe = task
        let data = await Task.detached {
            let bytes = pipe.fileHandleForReading.readDataToEndOfFile()
            task.waitUntilExit()
            return task.terminationStatus == 0 ? bytes : Data()
        }.value
        guard token == revision, !Task.isCancelled else { return }
        guard let list = try? JSONDecoder().decode(Inventory.self, from: data) else {
            pcProblem = "无法扫描存档或 Mod，请检查目录权限后重新扫描。"
            message = pcProblem
            return
        }
        pcRows = list.mods
        pcIssues = list.issues
        saveRows = list.saves
        pcProblem = ""
        let removed = pcSelected.refresh(pcRows) + saveSelected.refresh(saveRows)
        if allMods { pcSelected.includeAll(pcRows) }
        if allSaves { saveSelected.includeAll(saveRows) }
        if removed > 0 && result == nil { message = "有 \(removed) 项变化，请复核存档和 PC Mod。" }
    }

    func apply(_ selection: ModSelection, saves: Bool, recheck: Bool = true) {
        let old = keys
        if saves {
            saveSelected = selection
            allSaves = false
        } else {
            deselectedMods.formUnion(pcRows.filter { !$0.blocked }.map(\.key))
            deselectedMods.subtract(selection.keys)
            pcSelected = selection
            allMods = false
        }
        clear()
        if recheck && old != keys { refresh(onlyEnvironment: true) }
    }

    func chooseSaves() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.directoryURL = saveRoot
        panel.message = "选择包含各角色文件夹的 Saves 目录"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        saveRoot = url
        saveRows = []
        saveSelected = ModSelection()
        allSaves = true
        clear()
        refresh()
    }

    private func failure(_ error: Error) -> EnvironmentCheck {
        if error is OfflineKit.IntegrityFailure {
            return EnvironmentCheck(ready: false, items: [EnvironmentRow(id: "integrity", label: "助手完整性",
                state: "manual", detail: error.localizedDescription)])
        }
        return EnvironmentCheck(ready: false, items: [EnvironmentRow(id: "error", label: "环境检测",
            state: "invalid", detail: error.localizedDescription)])
    }

    private func command(_ tool: URL, _ args: [String]) throws -> (Process, Pipe) {
        guard let runner = Bundle.main.url(forResource: "offline", withExtension: "py") else {
            throw BuilderPython.Failure("助手文件不完整，请重新解压。")
        }
        let task = Process(), pipe = Pipe()
        task.executableURL = tool
        task.currentDirectoryURL = runner.deletingLastPathComponent()
        task.arguments = ["-IBu", runner.path] + args
        task.standardInput = FileHandle.nullDevice
        task.standardOutput = pipe
        task.standardError = pipe
        var env = ProcessInfo.processInfo.environment
        env["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin:/opt/homebrew/bin:/usr/local/bin"
        for key in ["PYTHONPATH", "PYTHONHOME", "PYTHONUSERBASE"] { env.removeValue(forKey: key) }
        if let toolRoot {
            env["STARDUO_OFFLINE_KIT"] = toolRoot.path
            env["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin"
            env["TMPDIR"] = toolRoot.path
        }
        task.environment = env
        try task.run()
        return (task, pipe)
    }

    private func checkCache() throws {
        let tools = cache.appendingPathComponent("tools")
        if (try? tools.resourceValues(forKeys: [.isSymbolicLinkKey]).isSymbolicLink) == true {
            throw BuilderPython.Failure("工具缓存不能是符号链接，请重新选择构建缓存。")
        }
        let location = cache.resolvingSymlinksInPath().standardizedFileURL.pathComponents
        if let game, location.starts(with: game.resolvingSymlinksInPath().standardizedFileURL.pathComponents) {
            throw BuilderPython.Failure("请把缓存设在 Steam 游戏目录之外。")
        }
    }

    private func runtime() async throws -> URL {
        let directory = try await kit.open(cache: cache)
        try Task.checkCancellation()
        toolRoot = directory
        return directory.appendingPathComponent("python/bin/python3")
    }

    private func inspect(prepare: Bool) async throws -> EnvironmentCheck {
        try checkCache()
        let tool = try await runtime()
        try Task.checkCancellation()
        if prepare && cancelling { throw CancellationError() }
        let (process, pipe) = try command(tool, [prepare ? "--prepare" : "--check",
                                                   cache.path, product.rawValue, keys])
        if prepare { current = process } else { probe = process }
        var report: EnvironmentCheck?
        for try await line in pipe.fileHandleForReading.bytes.lines {
            if let response = try? JSONDecoder().decode(EnvironmentCheck.self, from: Data(line.utf8)) {
                report = response
            } else if prepare { _ = event(line) }
        }
        let status = await Task.detached { process.waitUntilExit(); return process.terminationStatus }.value
        try Task.checkCancellation()
        if prepare && cancelling { throw CancellationError() }
        guard status == 0, let report else {
            throw BuilderPython.Failure("环境检测中断，请检查缓存位置并重试。")
        }
        return report
    }

    func prepare() async {
        guard !running else { return }
        endProbe()
        clear()
        start = Date()
        preparing = true
        running = true
        cancelling = false
        message = "正在准备依赖…"
        defer { running = false; preparing = false; current = nil; cancelling = false }
        do {
            let report = try await inspect(prepare: true)
            environment = report
            failed = !report.ready
            message = report.ready ? "依赖已补齐" :
                (report.manual == nil ? "部分依赖未就绪，请查看环境详情" : "请在环境详情中完成剩余设置")
            prefs.set(cache.path, forKey: "Cache")
        } catch {
            if cancelling || error is CancellationError {
                message = "已停止准备"
                Task { self.refresh() }
            } else {
                failed = true
                environment = failure(error)
                message = error.localizedDescription
            }
        }
    }

    private var generation = 0

    init() {
        let location = prefs.string(forKey: "Game").map { URL(fileURLWithPath: $0) }
            ?? files.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support/Steam/steamapps/common/Stardew Valley")
        select(location, automatic: true)
        refresh()
    }

    func clear() {
        failed = false
        textureCount = 0
        contentError = nil
        message = ""
        details = ""
        result = nil
    }

    func select(_ url: URL, automatic: Bool = false) {
        guard !running else { return }
        endProbe()
        gameDirectory = nil
        pcRows = []
        pcIssues = []
        pcProblem = ""
        pcSelected = ModSelection()
        deselectedMods.removeAll()
        allMods = true
        generation += 1
        let request = generation
        clear()
        valid = false
        verifyingGame = !automatic
        if !automatic {
            game = url
            gameNote = "正在核对游戏文件…"
        }
        Task {
            let check = await Task.detached { Game.find(url) }.value
            guard generation == request else { return }
            verifyingGame = false
            guard !running || preparing, check != nil || !automatic else { return }
            game = url
            gameDirectory = check?.directory
            refresh()
            valid = check?.valid == true
            gameNote = valid ? "已验证 1.6.15.24356" : check == nil
                ? "未找到游戏，请在 Steam「已安装文件」中点「浏览」"
                : "版本不匹配，请选择 Steam 版 1.6.15.24356"
        }
    }

    func choose(_ key: String) {
        guard !running else { return }
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canCreateDirectories = key != "Game"
        panel.canChooseFiles = key == "Game"
        if panel.canChooseFiles { panel.allowedContentTypes = [.applicationBundle, .folder] }
        panel.prompt = "选择"
        panel.message = key == "Game" ? "选择 Steam 中的 Stardew Valley 文件夹或游戏应用"
            : key == "Cache" ? "将在此文件夹内新建或复用 StarDuoBuilder 缓存" : "选择保存成品的文件夹"
        panel.directoryURL = key == "Game" ? game?.deletingLastPathComponent()
            : key == "Cache" ? cache.deletingLastPathComponent() : destination
        guard panel.runModal() == .OK, let url = panel.url else { return }
        clear()
        if key == "Game" { select(url) }
        else if key == "Cache" {
            close()
            cache = url.lastPathComponent == "StarDuoBuilder" ? url : url.appendingPathComponent("StarDuoBuilder")
            prefs.set(cache.path, forKey: "Cache")
            refresh()
        }
        else { destination = url }
    }

    private func event(_ text: String) -> URL? {
        if details.count > 12000 { details = String(details.suffix(6000)) }
        details += text + "\n"
        guard !cancelling else { return nil }
        if text.hasPrefix("正在检查电脑上的 Mod") { message = "正在核对 Mod 和前置…" }
        if text.hasPrefix("Verified the iOS template") { message = "正在适配本机 Steam 游戏…" }
        if text.hasPrefix("Copying and checking") { message = "正在校验并复制游戏资源…" }
        if text.hasPrefix("Custom textures: "), let count = Int(text.dropFirst("Custom textures: ".count)) {
            textureCount = count
            message = "自动保留 \(count) 张自定义贴图…"
        }
        if text.contains("Steam Content") {
            contentError = "素材检查未通过，请在构建记录中查看原因。"
        }
        if text.hasPrefix("Building the offline") { message = "正在生成百科、图标和存档支持…" }
        if text.hasPrefix("Writing the iPhone") { message = "正在封装并验证完整 IPA…" }
        if text.hasPrefix("正在准备") { message = text }
        guard let obj = try? JSONSerialization.jsonObject(with: Data(text.utf8)) as? [String:Any] else { return nil }
        if let path = obj["complete"] as? String { return URL(fileURLWithPath: path) }
        return nil
    }

    func cancel() {
        cancelling = true
        message = preparing ? "正在停止准备…" : "正在停止打包…"
        if let task = current, task.isRunning { task.terminate() }
    }

    func build() async {
        guard !running, !checking, let game, valid, pcProblem.isEmpty else { return }
        endProbe()
        clear()
        start = Date()
        running = true
        cancelling = false
        defer { running = false; current = nil; cancelling = false; refresh() }
        message = "正在检查构建环境…"
        do {
            try checkCache()
            let tool = try await runtime()
            guard !cancelling else {
                message = "已停止打包"; return
            }
            var args = [game.path, destination.path, cache.path, product.rawValue, "--frameworks", keys]
            guard let toolRoot else { throw BuilderPython.Failure("请重新扫描存档和 PC Mod。") }
            var plans: [URL] = []
            defer { for file in plans { try? files.removeItem(at: file) } }
            for (selection, options) in [(pcSelected, ["--pc-mods"]), (saveSelected, ["--saves", saveRoot.path])] {
                guard !selection.keys.isEmpty else { continue }
                let file = toolRoot.appendingPathComponent("selection-" + UUID().uuidString + ".json")
                try JSONEncoder().encode(selection.keys.sorted()).write(to: file, options: .withoutOverwriting)
                plans.append(file)
                args += options + [file.path]
            }
            let (process, pipe) = try command(tool, args)
            current = process
            var complete: URL?
            for try await line in pipe.fileHandleForReading.bytes.lines {
                if let path = event(line) { complete = path }
            }
            let code = await Task.detached { process.waitUntilExit(); return process.terminationStatus }.value
            if cancelling { message = "已停止打包"; return }
            guard code == 0, let file = complete, files.fileExists(atPath: file.path) else {
                failed = true
                if details.contains("No space left") { message = "磁盘空间不足，请更换缓存或保存位置。" }
                else if let contentError { message = contentError }
                else if details.contains("error: ") { message = String((details.components(separatedBy: "error: ").last ?? "").prefix(85)) }
                else { message = "打包未完成。请查看构建记录后重试。" }
                return
            }
            result = file
            message = "已生成 · 存档 \(saveSelected.keys.count) 个 · PC Mod \(pcSelected.keys.count) 个"
                + (textureCount > 0 ? " · 保留 \(textureCount) 张自定义贴图" : "")
            prefs.set(game.path, forKey: "Game")
            prefs.set(destination.path, forKey: "Destination")
            prefs.set(cache.path, forKey: "Cache")
        } catch {
            if let current, current.isRunning { current.terminate() }
            if cancelling || error is CancellationError { message = "已停止打包"; return }
            failed = true
            message = error.localizedDescription
            details += error.localizedDescription
        }
    }
}

enum Farm {
    static let ink = Color(red: 0.32, green: 0.16, blue: 0.12)
    static let caption = Color(red: 0.45, green: 0.25, blue: 0.14)
    static let success = Color(red: 0.16, green: 0.36, blue: 0.10)
    static let error = Color(red: 0.64, green: 0.13, blue: 0.08)
    static let warning = Color(red: 0.55, green: 0.23, blue: 0.02)
    static let alertFill = Color(red: 1, green: 0.81, blue: 0.48)
    static let field = Color(red: 1, green: 0.95, blue: 0.78)
    static let line = Color(red: 0.74, green: 0.42, blue: 0.20)
    static let sky = Color(red: 67/255, green: 157/255, blue: 238/255)
    static let parchment = Color(red: 1, green: 229/255, blue: 173/255)
    static let art: [String: NSImage] = {
        let images = Bundle.main.urls(forResourcesWithExtension: "png", subdirectory: "Art") ?? []
        var result: [String: NSImage] = [:]
        for url in images { result[url.deletingPathExtension().lastPathComponent] = NSImage(contentsOf: url) }
        return result
    }()
    static func sprite(_ name: String, _ width: CGFloat, _ height: CGFloat) -> some View {
        Image(nsImage: art[name] ?? NSImage()).resizable().interpolation(.none)
            .frame(width: width, height: height).accessibilityHidden(true)
    }
}

private struct PixelButton: ButtonStyle {
    let texture: String
    let width: CGFloat
    let height: CGFloat
    @Environment(\.isEnabled) private var enabled
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: texture == "go" ? 18 : 16, weight: .bold))
            .foregroundStyle(texture == "go" ? Color.white : Farm.ink)
            .shadow(color: texture == "go" ? .black.opacity(0.4) : .white.opacity(0.6), radius: 0, y: 1)
            .offset(y: -1)
            .frame(width: width, height: height)
            .background(Farm.sprite(texture, width, height))
            .contentShape(Rectangle())
            .saturation(enabled ? 1 : 0.36).opacity(enabled ? 1 : 0.76)
            .brightness(configuration.isPressed ? -0.08 : 0)
            .offset(y: configuration.isPressed ? 2 : 0)
    }
}

private struct DividerLine: View {
    var body: some View {
        VStack(spacing: 0) {
            Farm.line.opacity(0.65).frame(height: 2)
            Farm.field.frame(height: 2)
        }
    }
}

private struct ActionLink: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label.underline()
            .foregroundStyle(configuration.isPressed ? Farm.ink : Farm.success)
            .fontWeight(.semibold).padding(.vertical, 3).contentShape(Rectangle())
    }
}

private struct WorkingIndicator: View {
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    var body: some View {
        TimelineView(.animation(minimumInterval: 0.25, paused: reduceMotion)) { tick in
            let index = Int(tick.date.timeIntervalSinceReferenceDate * 4) % 4
            HStack(spacing: 2) {
                ForEach(0..<4, id: \.self) { i in
                    Rectangle().fill(i == index ? Farm.success : Farm.line.opacity(0.6))
                        .frame(width: 4, height: 12)
                }
            }
        }.accessibilityHidden(true)
    }
}

private struct FolderRow: View {
    let title: String
    let icon: String
    let url: URL?
    var note: String = ""
    var valid = false
    let action: () -> Void

    var body: some View {
        HStack(spacing: 12) {
            HStack(spacing: 8) {
                Farm.sprite(icon, 26, 26)
                Text(title).font(.system(size: 16, weight: .bold))
            }.frame(width: 116, alignment: .leading)
            Button(action: action) {
                HStack(spacing: 8) {
                    Text(url?.lastPathComponent ?? "选择或拖入 Steam 游戏文件夹")
                        .font(.system(size: 14, weight: .medium))
                        .foregroundStyle(url == nil ? Farm.caption : Farm.ink)
                        .lineLimit(1).truncationMode(.middle)
                    Spacer(minLength: 0)
                    if valid { Farm.sprite("check", 18, 18) }
                }.padding(.horizontal, 12).frame(height: 38)
                    .background(Farm.field)
                    .overlay(Rectangle().strokeBorder(Farm.line.opacity(0.75), lineWidth: 2))
                    .contentShape(Rectangle())
            }.buttonStyle(.plain).help([url?.path, note.isEmpty ? nil : note].compactMap { $0 }.joined(separator: "\n"))
            Button(url == nil ? "选择" : "更改", action: action)
                .buttonStyle(PixelButton(texture: "wood", width: 96, height: 40))
                .accessibilityLabel("选择" + title)
        }
    }
}

private struct FrameworkPicker: View {
    @ObservedObject var model: Builder
    @State var automatic: Bool
    @State var choices: Set<String>
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("前置框架").font(.title3.bold())
            Picker("匹配方式", selection: $automatic) {
                Text("自动匹配").tag(true)
                Text("手动选择").tag(false)
            }.labelsHidden().pickerStyle(.segmented)
            Text(automatic ? "优先使用电脑上的框架。仅为已选 Mod 匹配缺少的必需框架。" :
                    "勾选后使用内置版本。电脑上同名框架及其配置不会随包带入。")
                .font(.callout).foregroundStyle(Farm.caption).fixedSize(horizontal: false, vertical: true)
            if automatic && !model.automaticFrameworks {
                Text("确定后将重新扫描，匹配结果会显示在主窗口。")
                    .frame(height: 90).foregroundStyle(Farm.caption)
            } else {
                ForEach(FrameworkChoice.allCases, id: \.self) { choice in
                    Toggle(choice.note, isOn: Binding(get: {
                        (automatic ? model.selected : choices).contains(choice.rawValue)
                    }, set: { on in
                        if on { choices.insert(choice.rawValue) } else { choices.remove(choice.rawValue) }
                    })).disabled(automatic)
                }
            }
            DividerLine()
            HStack {
                Spacer()
                Button("取消") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("确定") {
                    model.configureFrameworks(automatic: automatic, choices: choices)
                    dismiss()
                }.keyboardShortcut(.defaultAction)
            }
        }.padding(24).frame(width: 484).background(Farm.parchment).foregroundStyle(Farm.ink)
            .overlay(Rectangle().strokeBorder(Farm.line, lineWidth: 4)).preferredColorScheme(.light)
    }
}

private struct ContentRowStyle: ButtonStyle {
    @Environment(\.isEnabled) private var enabled
    @State private var hovering = false

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .background(configuration.isPressed ? Farm.line.opacity(0.30) :
                            hovering && enabled ? Farm.field : Color.clear)
            .contentShape(Rectangle())
            .onHover { hovering = $0 }
            .opacity(enabled ? 1 : 0.65)
    }
}

private struct Panel: View {
    @ObservedObject var model: Builder
    private enum Sheet: Int, Identifiable {
        case cache, log, environment
        var id: Int { rawValue }
    }
    @State private var sheet: Sheet?
    @State private var dragging = false
    @State private var stopping = false
    @State private var pickingFrameworks = false
    @State private var hoveredSite: String?
    @State private var pickingMods = false
    @State private var showModReport = false
    @State private var showBlockedMods = false
    @State private var pickingSaves = false
    @State private var updateHovered = false

    private var title: some View {
        HStack(spacing: 10) {
            Text("打包助手").font(.system(size: 17, weight: .heavy)).tracking(2)
                .shadow(color: Farm.field, radius: 0, y: 1)
                .frame(width: 74, height: 26)
            Button {
                Task { await checkUpdate() }
            } label: {
                HStack(spacing: 0) {
                    Text("v" + version).font(.system(size: 13, weight: .bold, design: .rounded))
                        .frame(width: 44)
                    Farm.ink.opacity(0.38).frame(width: 1, height: 14)
                    HStack(spacing: 4) {
                        Farm.sprite("refresh", 16, 16)
                        Text(model.updateStatus.isEmpty ? "检查更新" : model.updateStatus)
                            .font(.system(size: 13, weight: .bold))
                    }.frame(width: 82)
                }.lineLimit(1).minimumScaleFactor(0.7)
            }.buttonStyle(PixelButton(texture: "tab-on", width: 136, height: 26))
                .brightness(updateHovered && !model.running && model.updateStatus.isEmpty ? 0.08 : 0)
                .onHover { updateHovered = $0 }
                .disabled(model.running)
                .accessibilityLabel("检查更新，当前版本 " + version)
                .help("检查 GitHub 正式版，确认后才下载")
        }
    }

    @MainActor private func checkUpdate() async {
        guard !model.running, model.updateStatus.isEmpty else { return }
        model.updateStatus = "检查中…"
        defer { model.updateStatus = "" }
        let dialog = NSAlert()
        do {
            guard let next = try await BuilderUpdate.latest(installed: version) else {
                dialog.messageText = "当前已是最新正式版"
                dialog.informativeText = "StarDuo 打包助手 v" + version
                dialog.runModal()
                return
            }
            dialog.messageText = "更新打包助手到 v" + next.version + "？"
            dialog.informativeText = next.summary + "\n\n将下载 " +
                ByteCountFormatter.string(fromByteCount: Int64(next.size), countStyle: .file) +
                " 的 DMG，校验后自动推出磁盘、替换助手并重启。游戏文件和已生成的安装包保持原样。"
            dialog.addButton(withTitle: "更新并重启")
            dialog.addButton(withTitle: "稍后").keyEquivalent = "\u{1b}"
            dialog.addButton(withTitle: "查看发布页")
            let choice = dialog.runModal()
            if choice == .alertThirdButtonReturn { NSWorkspace.shared.open(BuilderUpdate.page); return }
            guard choice == .alertFirstButtonReturn else { return }
            model.updateStatus = "更新中…"
            try await BuilderUpdate.install(next)
            model.updateStatus = ""
            NSApplication.shared.terminate(nil)
        } catch {
            let warning = NSAlert()
            warning.messageText = "未完成更新"
            warning.informativeText = error.localizedDescription
            warning.addButton(withTitle: "关闭")
            warning.addButton(withTitle: "查看发布页")
            if warning.runModal() == .alertSecondButtonReturn { NSWorkspace.shared.open(BuilderUpdate.page) }
        }
    }

    private var choices: some View {
        HStack(spacing: 16) {
            ForEach(Product.allCases, id: \.self) { product in
                let selected = model.product == product
                Button {
                    guard !selected else { return }
                    model.product = product
                    model.clear()
                    model.refresh()
                } label: {
                    HStack(spacing: 9) {
                        Farm.sprite(product == .ipa ? "phone" : "monitor", 32, 32)
                        Text(product.title)
                    }.frame(maxWidth: .infinity)
                        .overlay(alignment: .trailing) {
                            if selected { Farm.sprite("check", 24, 24).padding(.trailing, 16) }
                        }
                }.buttonStyle(PixelButton(texture: selected ? "tab-on" : "tab-off", width: 296, height: 48))
                    .accessibilityAddTraits(selected ? .isSelected : [])
                    .accessibilityLabel(product.title)
            }
        }.accessibilityElement(children: .contain).accessibilityLabel("生成类型")
    }

    private func contentRow(_ title: String, icon: String, value: String, warning: String = "",
                            help: String, enabled: Bool = true, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(spacing: 0) {
                Farm.sprite(icon, 25, 25).drawingGroup().frame(width: 34, alignment: .leading)
                Text(title).font(.system(size: 15, weight: .semibold)).frame(width: 94, alignment: .leading)
                Text(value).font(.system(size: 15)).foregroundStyle(Farm.caption)
                    .lineLimit(1).minimumScaleFactor(0.88)
                Spacer(minLength: 4)
                if !warning.isEmpty {
                    Text(warning).font(.system(size: 13, weight: .semibold)).foregroundStyle(Farm.warning)
                        .padding(.horizontal, 8).frame(height: 24).background(Farm.alertFill)
                        .padding(.trailing, 14)
                }
                Farm.sprite("next", 16, 16).drawingGroup().padding(.trailing, 6)
            }.frame(height: 44).contentShape(Rectangle())
        }.buttonStyle(ContentRowStyle()).help(help)
            .accessibilityLabel(title + "，" + value + (warning.isEmpty ? "" : "，" + warning))
            .disabled(model.checking || !enabled)
    }

    private func openMods(problems: Bool) {
        showModReport = problems && model.pcIssues.contains { !["bundle", "skip"].contains($0.kind) }
        showBlockedMods = problems && !showModReport
        pickingMods = true
    }

    private var rowLine: some View {
        Farm.line.opacity(0.42).frame(height: 1).padding(.leading, 34)
    }

    private var contents: some View {
        let pending = model.blockedMods
        let placeholder = model.checking ? "正在检查…" : !model.valid ? "等待选择游戏目录" :
            !model.pcProblem.isEmpty ? "扫描失败，请重新扫描" : ""
        return VStack(spacing: 0) {
            HStack {
                Text("本次打包内容").font(.system(size: 17, weight: .bold))
                Spacer()
                Text("可能含个人数据，仅供自用").foregroundStyle(Farm.caption).font(.system(size: 13))
            }.frame(height: 34)
            contentRow("存档", icon: "save-slot",
                       value: placeholder.isEmpty ? "已选 \(model.saveSelected.keys.count) 个" : placeholder,
                       warning: placeholder.isEmpty && model.blockedSaves > 0 ? "有存档需检查" : "",
                       help: "管理存档，或更改 Saves 目录", enabled: model.valid) {
                pickingSaves = true
            }.overlay(alignment: .bottom) { rowLine.allowsHitTesting(false) }
            contentRow("Mod", icon: "puzzle",
                       value: placeholder.isEmpty ? "已选 \(model.pcSelected.keys.count) 个" : placeholder,
                       warning: pending > 0 && placeholder.isEmpty ? "\(pending) 个需处理" : "",
                       help: "管理 Mod，查看需处理项目", enabled: model.valid) {
                openMods(problems: false)
            }.overlay(alignment: .bottom) { rowLine.allowsHitTesting(false) }
            contentRow("前置框架", icon: "layers", value: model.frameworkCount, help: model.frameworkSummary) {
                pickingFrameworks = true
            }
        }
    }

    private func prepare() {
        sheet = nil
        Task {
            await model.prepare()
            if model.failed { sheet = .environment }
        }
    }

    private func follow(_ action: Builder.Destination) {
        switch action {
        case .game: model.choose("Game")
        case .environment: sheet = .environment
        case .mods: openMods(problems: true)
        case .saves: pickingSaves = true
        case .rescan: model.refresh()
        }
    }

    private var health: some View {
        let manualOnly = model.environment?.manual != nil &&
            model.environment?.missing.allSatisfy { $0.state == "manual" } == true
        let info = model.notice
        let label = HStack(spacing: 8) {
            if info.icon.isEmpty { WorkingIndicator() }
            else { Farm.sprite(info.icon, 20, 20).drawingGroup() }
            Text(info.text).font(.system(size: 14, weight: .semibold))
                .lineLimit(1).minimumScaleFactor(0.86)
                .foregroundStyle(info.icon == "check" ? Farm.success : info.icon == "stop" ? Farm.error :
                                    info.icon == "attention" ? Farm.warning : Farm.ink)
        }.frame(height: 38).contentShape(Rectangle())
        return HStack(spacing: 8) {
            if let action = info.action {
                Button { follow(action) } label: { label }
                    .buttonStyle(ContentRowStyle()).help("点击查看或处理")
            } else { label }
            Spacer(minLength: 4)
            if !manualOnly {
                Button("环境详情") { sheet = .environment }.buttonStyle(ActionLink())
                    .help("查看检测结果、重新检测或管理构建缓存")
                    .disabled(model.environment == nil)
            }
            if model.environment?.ready == false && !model.checking && !model.preparing {
                Button(manualOnly ? "查看要求" : "一键补齐") {
                    if manualOnly { sheet = .environment } else { prepare() }
                }.buttonStyle(PixelButton(texture: "wood", width: 112, height: 38))
                    .help("下载缺失的公开依赖和勾选的前置 Mod。Apple 工具需单独安装。")
                    .padding(.leading, 8)
            }
        }.font(.system(size: 14)).frame(height: 40)
    }

    private var environmentDetails: some View {
        VStack(alignment: .leading, spacing: 12) {
            if model.checking { Text(model.environmentText) }
            ForEach(model.environment?.items ?? []) { row in
                HStack(alignment: .top, spacing: 10) {
                    Group {
                        if row.ok { Farm.sprite("check", 18, 18) }
                        else { Text("!").bold().foregroundStyle(Farm.error) }
                    }.frame(width: 18)
                    Text(row.label).fontWeight(.semibold).frame(width: 184, alignment: .leading)
                    Text(row.detail).foregroundStyle(row.ok ? Farm.caption : Farm.error)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            DividerLine()
            Text("建议预留 4 GB。已内置打包工具，不勾选前置 Mod 即可直接打包。缺少前置时，点「一键补齐」联网下载并校验。")
                .foregroundStyle(Farm.caption)
        }.font(.system(size: 14))
    }

    private func website(_ title: String, icon: String, url: String) -> some View {
        Link(destination: URL(string: url)!) {
            Group {
                if Farm.art[icon] != nil {
                    // Rasterize at the displayed size so AppKit keeps the hard pixel edges.
                    Farm.sprite(icon, 36, 36).drawingGroup()
                } else {
                    Text(title).font(.caption.bold()).foregroundStyle(Farm.ink)
                }
            }
            .offset(y: hoveredSite == icon ? -2 : 0)
            .frame(width: 46, height: 46)
            .contentShape(Rectangle())
        }.buttonStyle(.plain)
            .help(title).accessibilityLabel("打开" + title)
            .onHover { inside in
                if inside || hoveredSite == icon { hoveredSite = inside ? icon : nil }
            }
    }

    private var footer: some View {
        HStack(spacing: 12) {
            VStack(alignment: .leading, spacing: 6) {
                if model.running {
                    HStack(spacing: 8) {
                        WorkingIndicator()
                        Text(model.message).fontWeight(.semibold)
                        Text(model.start, style: .timer).monospacedDigit().foregroundStyle(Farm.caption)
                    }
                } else if model.message.isEmpty {
                    HStack(spacing: 18) {
                        HStack(spacing: 6) {
                            Farm.sprite("sprout", 22, 22)
                            Text("by Poshanka").font(.system(size: 16, weight: .bold))
                        }.frame(width: 134, alignment: .leading)
                        Rectangle().fill(Farm.line.opacity(0.65)).frame(width: 2, height: 24)
                        HStack(spacing: 2) {
                            website("GitHub", icon: "github", url: "https://github.com/Poshandka/StarDuo")
                            website("小红书", icon: "redbook", url: "https://xhslink.com/o/3VwQf1aEJ3h")
                        }
                    }
                } else {
                    Text(model.message).foregroundStyle(model.failed ? Farm.error : Farm.success)
                        .fontWeight(.semibold).lineLimit(2).help(model.message)
                }
                if model.result != nil || !model.details.isEmpty {
                    HStack(spacing: 12) {
                        if model.result != nil {
                            Button("再次生成") { Task { await model.build() } }
                        }
                        if !model.details.isEmpty {
                            Button("查看构建记录") { sheet = .log }
                        }
                    }.buttonStyle(ActionLink()).foregroundStyle(Farm.caption).font(.system(size: 13, weight: .medium))
                }
            }.font(.system(size: 15)).frame(maxWidth: .infinity, minHeight: 62, alignment: .leading)
            if model.running {
                Button("停止") { stopping = true }.disabled(model.cancelling)
                    .buttonStyle(PixelButton(texture: "wood", width: 96, height: 40))
            } else {
                Button {
                    if let file = model.result { NSWorkspace.shared.activateFileViewerSelecting([file]) }
                    else { Task { await model.build() } }
                } label: {
                    Text(model.result == nil ? "生成" + model.product.title : "打开所在文件夹")
                }.buttonStyle(PixelButton(texture: "go", width: 200, height: 52))
                    .keyboardShortcut(.defaultAction).disabled(!model.canBuild)
            }
        }
    }

    var body: some View {
        ZStack(alignment: .topLeading) {
            VStack(spacing: 0) {
                Farm.sprite("farm", 720, 510).offset(y: -8).frame(height: 110, alignment: .top).clipped()
                Farm.sprite("farm", 720, 676).frame(height: 530, alignment: .bottom).clipped()
            }
            title.position(x: 360, y: 80)
            Farm.sprite("panel", 664, 504).position(x: 360, y: 362)
            VStack(spacing: 0) {
                Group {
                    choices
                    Text(model.game != nil && !model.valid ? model.gameNote : model.product.note)
                        .font(.system(size: 14, weight: .medium)).lineLimit(1).minimumScaleFactor(0.85)
                        .foregroundStyle(model.game != nil && !model.valid ? Farm.error : Farm.caption)
                        .frame(height: 32)
                    DividerLine()
                    FolderRow(title: "游戏目录", icon: "folder", url: model.game,
                              note: model.gameNote, valid: model.valid) { model.choose("Game") }.padding(.top, 6)
                    FolderRow(title: "保存到", icon: "chest", url: model.destination) { model.choose("Destination") }
                        .padding(.top, 8)
                    DividerLine().padding(.top, 9)
                    contents.padding(.vertical, 1)
                    DividerLine()
                    health
                }.disabled(model.running)
                footer
            }.frame(width: 608).padding(.top, 134).padding(.leading, 56)
            if dragging {
                Text("松开以选择游戏文件夹").font(.system(size: 19, weight: .bold))
                    .frame(width: 608, height: 184).background(Farm.field)
                    .overlay(Rectangle().strokeBorder(Farm.success, style: StrokeStyle(lineWidth: 3, dash: [8, 5])))
                    .position(x: 360, y: 360).allowsHitTesting(false)
            }
        }.frame(width: 720, height: 640)
        .disabled(!model.updateStatus.isEmpty)
        .foregroundStyle(Farm.ink).tint(Farm.success).preferredColorScheme(.light)
        .dropDestination(for: URL.self) { urls, _ in
            guard !model.running, model.updateStatus.isEmpty, urls.count == 1, let first = urls.first, first.isFileURL else { return false }
            model.select(first)
            return true
        } isTargeted: { dragging = $0 && !model.running }
        .alert(model.preparing ? "停止补齐依赖？" : "停止本次打包？", isPresented: $stopping) {
            Button("继续", role: .cancel) {}
            Button("停止", role: .destructive) { model.cancel() }
        } message: { Text("已生成的安装包和游戏目录不会被删除。") }
        .sheet(isPresented: $pickingFrameworks) {
            FrameworkPicker(model: model, automatic: model.automaticFrameworks, choices: model.selected)
        }
        .sheet(isPresented: $pickingMods) {
            PCModPicker(rows: model.pcRows, problem: model.pcProblem, draft: model.pcSelected,
                        apply: { model.apply($0, saves: false) }, scan: { draft, repairing in
                            if draft.keys != model.pcSelected.keys { model.apply(draft, saves: false, recheck: false) }
                            if repairing {
                                model.refresh(afterRepair: {
                                    showModReport = !model.pcIssues.isEmpty
                                    showBlockedMods = false
                                    pickingMods = true
                                })
                            } else { model.refresh() }
                        }, issues: model.pcIssues, assisting: showModReport, filter: showBlockedMods ? 2 : 0)
        }
        .sheet(isPresented: $pickingSaves) {
            PCModPicker(rows: model.saveRows, problem: model.pcProblem, draft: model.saveSelected,
                        apply: { model.apply($0, saves: true) }, scan: { _, _ in model.refresh() },
                        saveRoot: model.saveRoot, choose: { model.chooseSaves() })
        }
        .sheet(item: $sheet) { page in
            VStack(alignment: .leading, spacing: 16) {
                Text(page == .cache ? "构建缓存" : page == .environment ? "环境详情" : "构建记录").font(.system(size: 20, weight: .bold))
                DividerLine()
                if page == .environment { environmentDetails }
                else if page == .cache {
                    FolderRow(title: "工具与依赖", icon: "chest", url: model.cache) { model.choose("Cache") }
                    Text("打包工具在这里临时展开，退出助手后会清理。下载过的前置 Mod 会保留在缓存里。")
                        .font(.system(size: 14)).fixedSize(horizontal: false, vertical: true)
                } else {
                    ScrollView {
                        Text(model.details).font(.system(size: 12, design: .monospaced)).textSelection(.enabled)
                            .frame(maxWidth: .infinity, alignment: .leading)
                    }.padding().frame(height: 256).background(Farm.field)
                }
                HStack {
                    if page == .environment {
                        Button("重新检测") { model.refresh() }.buttonStyle(ActionLink()).disabled(model.checking)
                        Button("构建缓存") { sheet = .cache }.buttonStyle(ActionLink())
                        if model.environment?.missing.contains(where: { $0.state != "manual" }) == true {
                            Button("一键补齐", action: prepare).buttonStyle(ActionLink()).disabled(model.checking)
                        }
                    }
                    if page == .log { Text("记录可能包含本机路径。").foregroundStyle(Farm.caption) }
                    Spacer()
                    Button("完成") { sheet = nil }.keyboardShortcut(.defaultAction)
                        .buttonStyle(PixelButton(texture: "wood", width: 96, height: 40))
                }
            }.padding(26).frame(width: 580).background(Farm.parchment).foregroundStyle(Farm.ink)
                .overlay(Rectangle().strokeBorder(Farm.line, lineWidth: 5))
        }
    }
}

@main
@MainActor
final class App: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private var window: NSWindow!
    private var model: Builder!
    static func main() {
        let app = NSApplication.shared
        let delegate = App()
        app.setActivationPolicy(.regular)
        app.delegate = delegate
        withExtendedLifetime(delegate) { app.run() }
    }
    func applicationDidFinishLaunching(_ notification: Notification) {
        model = Builder()
        let menu = NSMenu()
        let appMenu = NSMenu()
        menu.addItem(withTitle: "", action: nil, keyEquivalent: "").submenu = appMenu
        appMenu.addItem(withTitle: "退出 StarDuo 打包助手", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        let edit = NSMenu(title: "编辑")
        menu.addItem(withTitle: "", action: nil, keyEquivalent: "").submenu = edit
        edit.addItem(withTitle: "拷贝", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        edit.addItem(withTitle: "全选", action: #selector(NSResponder.selectAll(_:)), keyEquivalent: "a")
        NSApp.mainMenu = menu
        let view = NSHostingView(rootView: Panel(model: model))
        window = NSWindow(contentRect: CGRect(origin: .zero, size: NSSize(width: 720, height: 640)),
                          styleMask: [.titled, .closable, .miniaturizable], backing: .buffered, defer: false)
        window.title = "StarDuo 打包助手"
        window.titleVisibility = .hidden
        window.titlebarAppearsTransparent = true
        window.backgroundColor = NSColor(Farm.sky)
        window.appearance = NSAppearance(named: .aqua)
        window.delegate = self
        window.isReleasedWhenClosed = false
        window.contentView = view
        window.setContentSize(view.fittingSize)
        window.center()
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }
    func applicationWillTerminate(_ notification: Notification) { model?.close() }
    func windowShouldClose(_ sender: NSWindow) -> Bool { canClose() }
    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        canClose() ? .terminateNow : .terminateCancel
    }
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }
    private func canClose() -> Bool {
        if model?.updateStatus.isEmpty == false { return false }
        guard model?.running == true else { return true }
        let alert = NSAlert()
        alert.messageText = model.preparing ? "正在补齐依赖" : "正在打包"
        alert.informativeText = "请等待任务完成，或先在窗口里停止本次任务。"
        alert.runModal()
        return false
    }
}
