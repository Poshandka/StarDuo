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
        case .ipa: return "含完整资源，适用于 iPhone 和 iPad。安装前需自行签名。"
        case .mac: return "生成 Mac 版 ZIP，解压后打开 Stardew.app。"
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
    @Published var gameNote = "支持游戏文件夹、.app 或 Contents"
    @Published var destination = URL(fileURLWithPath: prefs.string(forKey: "Destination")
        ?? files.urls(for: .downloadsDirectory, in: .userDomainMask)[0].path)
    @Published var cache = URL(fileURLWithPath: prefs.string(forKey: "Cache")
        ?? files.urls(for: .cachesDirectory, in: .userDomainMask)[0].appendingPathComponent("StarDuoBuilder").path)
    @Published var product = Product.ipa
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
    @Published private(set) var offline = OfflineKit.bundled && prefs.string(forKey: "BuilderEngine") != "source"
    @Published var selected = Set(prefs.stringArray(forKey: "BundledModKeys")
        ?? (OfflineKit.bundled ? [] : FrameworkChoice.allCases.map(\.rawValue)))
    @Published var environment: EnvironmentCheck?
    @Published var checking = false
    @Published var preparing = false
    private var scan: Task<Void, Never>?
    private var probe: Process?
    private var bootstrap: Task<URL, Error>?
    private var revision = 0

    var keys: String { FrameworkChoice.keys(selected) }
    var environmentText: String {
        if preparing { return cancelling ? "正在停止…" : "正在补齐依赖…" }
        if checking { return offline && toolRoot == nil ? "正在展开离线组件…" : "正在检测环境…" }
        return environment?.summary ?? "未完成检测"
    }

    func switchEngine() {
        guard OfflineKit.bundled, !running else { return }
        offline.toggle()
        prefs.set(offline ? "offline" : "source", forKey: "BuilderEngine")
        clear()
        refresh()
    }

    func close() {
        endProbe()
        kit.close()
        toolRoot = nil
    }

    func toggle(_ choice: FrameworkChoice) {
        guard !running else { return }
        if !selected.insert(choice.rawValue).inserted { selected.remove(choice.rawValue) }
        prefs.set(selected.sorted(), forKey: "BundledModKeys")
        clear()
        refresh()
    }

    private func endProbe() {
        revision += 1
        scan?.cancel()
        if let probe, probe.isRunning { probe.terminate() }
        probe = nil
        checking = false
    }

    func refresh() {
        guard !running else { return }
        endProbe()
        environment = nil
        checking = true
        let token = revision
        scan = Task {
            do {
                try await Task.sleep(for: .milliseconds(240))
                let report = try await inspect(prepare: false)
                if token == self.revision { self.environment = report }
            } catch {
                if token == self.revision {
                    self.environment = self.failure(error)
                }
            }
            if token == self.revision { self.checking = false; self.probe = nil }
        }
    }

    private func failure(_ error: Error) -> EnvironmentCheck {
        EnvironmentCheck(ready: false, items: [EnvironmentRow(id: "error", label: "环境检测",
            state: "invalid", detail: error.localizedDescription)])
    }

    private func command(_ tool: URL, _ args: [String]) throws -> (Process, Pipe) {
        guard let runner = Bundle.main.url(forResource: offline ? "offline" : "runner", withExtension: "py") else {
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
        if offline, let toolRoot {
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

    private func runtime(allowDownload: Bool) async throws -> URL? {
        let folder = cache
        if offline {
            let directory = try await kit.open(cache: folder)
            try Task.checkCancellation()
            toolRoot = directory
            return directory.appendingPathComponent("python/bin/python3")
        }
        let installed = await Task.detached { BuilderPython.locate(cache: folder) }.value
        try Task.checkCancellation()
        if let installed { return installed }
        guard allowDownload, !cancelling else { return nil }
        message = "正在准备独立 Python…"
        let download = Task.detached { try await BuilderPython.provision(cache: folder) }
        bootstrap = download
        defer { bootstrap = nil }
        return try await download.value
    }

    private func inspect(prepare: Bool) async throws -> EnvironmentCheck {
        try checkCache()
        guard let tool = try await runtime(allowDownload: prepare) else {
            return EnvironmentCheck(ready: false, items: [
                EnvironmentRow(id: "python", label: "Python 3.12+", state: "missing",
                    detail: "点「一键补齐」下载独立 Python，再检查其余工具。")
            ])
        }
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
        if offline { return report }
        let python = EnvironmentRow(id: "python", label: "Python 3.12+", state: "ready",
            detail: tool.path.hasPrefix(cache.path + "/") ? "助手独立运行时" : "已使用本机 Python")
        return EnvironmentCheck(ready: report.ready, items: [python] + report.items)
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
            message = report.ready ? "依赖已补齐，可以打包" :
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

    func handleAppleTools() {
        if product == .ipa {
            if let link = URL(string: "https://developer.apple.com/download/all/?q=Xcode") {
                NSWorkspace.shared.open(link)
            }
        } else {
            let task = Process()
            task.executableURL = URL(fileURLWithPath: "/usr/bin/xcode-select")
            task.arguments = ["--install"]
            try? task.run()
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
        message = ""
        details = ""
        result = nil
    }

    func select(_ url: URL, automatic: Bool = false) {
        guard !running else { return }
        generation += 1
        let request = generation
        clear()
        valid = false
        if !automatic {
            game = url
            gameNote = "正在核对游戏文件…"
        }
        Task {
            let check = await Task.detached { Game.find(url) }.value
            guard generation == request, !running || preparing, check != nil || !automatic else { return }
            game = url
            if !automatic || environment?.items.first?.id == "error" { refresh() }
            valid = check?.valid == true
            gameNote = valid ? "已验证 Steam 版 1.6.15.24356" : check == nil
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
        if text.hasPrefix("Verified the iOS template") { message = "正在适配本机 Steam 游戏…" }
        if text.hasPrefix("Copying and checking") { message = "正在校验并复制游戏资源…" }
        if text.hasPrefix("Building the offline") { message = "正在生成百科、图标和存档支持…" }
        if text.hasPrefix("Writing the iPhone") { message = "正在封装并验证完整 IPA…" }
        if text.hasPrefix("正在准备") { message = text }
        if text.hasPrefix("Installing the .NET") { message = "正在安装 .NET iOS 工具…" }
        if text.hasPrefix("Downloading ") { message = "正在下载并校验公开依赖…" }
        if text.hasPrefix("Preparing the public") { message = "正在编译游戏框架和 Mod 加载器…" }
        if text.hasPrefix("Compiling for iPhone") { message = "正在准备 iOS 游戏核心…" }
        if text.hasPrefix("Compiling the Mac") { message = "正在制作 Mac 桌面版…" }
        guard let obj = try? JSONSerialization.jsonObject(with: Data(text.utf8)) as? [String:Any] else { return nil }
        if let path = obj["complete"] as? String { return URL(fileURLWithPath: path) }
        switch obj["step"] as? String {
        case "generate-save-serializers": message = "正在编译存档读写组件…"
        case "stage-steam-content": message = "正在准备本地资源…"
        case "build-native-ui-ios-arm64": message = "正在编译触控界面和副屏…"
        case "compile-ios-arm64": message = "正在编译 iPhone 和 iPad 应用…"
        case "verify-aot-ios-arm64": message = "正在验证预编译组件…"
        case "package-single-ipa": message = "正在写入并校验 IPA…"
        default: break
        }
        return nil
    }

    func cancel() {
        cancelling = true
        message = preparing ? "正在停止准备…" : "正在停止打包…"
        bootstrap?.cancel()
        if let task = current, task.isRunning { task.terminate() }
    }

    func build() async {
        guard !running, let game, valid else { return }
        endProbe()
        clear()
        start = Date()
        running = true
        cancelling = false
        defer { running = false; current = nil; cancelling = false; refresh() }
        message = "正在检查构建环境…"
        do {
            try checkCache()
            guard let tool = try await runtime(allowDownload: true), !cancelling else {
                message = "已停止打包"; return
            }
            let (process, pipe) = try command(tool, [game.path, destination.path, cache.path,
                                                       product.rawValue, "--frameworks", keys])
            current = process
            var complete: URL?
            for try await line in pipe.fileHandleForReading.bytes.lines {
                if let path = event(line) { complete = path }
            }
            let code = await Task.detached { process.waitUntilExit(); return process.terminationStatus }.value
            if cancelling { message = "已停止打包"; return }
            guard code == 0, let file = complete, files.fileExists(atPath: file.path) else {
                failed = true
                if details.contains("Select Xcode") { message = "请检查 Xcode 和 iOS SDK 版本，详见构建记录。" }
                else if details.contains("No space left") { message = "磁盘空间不足，请更换缓存或保存位置。" }
                else if details.contains("error: ") { message = String((details.components(separatedBy: "error: ").last ?? "").prefix(85)) }
                else { message = "打包未完成。请查看构建记录后重试。" }
                return
            }
            result = file
            message = "已生成 " + file.lastPathComponent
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

private enum Farm {
    static let ink = Color(red: 0.32, green: 0.16, blue: 0.12)
    static let caption = Color(red: 0.45, green: 0.25, blue: 0.14)
    static let success = Color(red: 0.16, green: 0.36, blue: 0.10)
    static let error = Color(red: 0.64, green: 0.13, blue: 0.08)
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
        VStack(spacing: 6) {
            HStack(spacing: 8) {
                Farm.sprite(icon, 28, 28)
                Text(title).font(.system(size: 16, weight: .bold))
                Spacer(minLength: 4)
                if !note.isEmpty {
                    HStack(spacing: 4) {
                        if valid { Farm.sprite("check", 18, 18) }
                        Text(note).font(.system(size: 13, weight: .medium))
                            .lineLimit(1).minimumScaleFactor(0.86).help(note)
                    }
                    .foregroundStyle(valid ? Farm.success : url == nil ? Farm.caption : Farm.error)
                }
            }
            HStack(spacing: 12) {
                Button(action: action) {
                    Text(url?.path ?? "将 Stardew Valley 文件夹拖到这里")
                        .font(.system(size: 14, weight: .medium))
                        .foregroundStyle(url == nil ? Farm.caption : Farm.ink)
                        .lineLimit(1).truncationMode(.middle)
                        .padding(.horizontal, 12).frame(maxWidth: .infinity, minHeight: 38, alignment: .leading)
                        .background(Farm.field)
                        .overlay(alignment: .top) { Farm.line.opacity(0.3).frame(height: 5) }
                        .overlay(Rectangle().strokeBorder(Farm.line, lineWidth: 2))
                        .contentShape(Rectangle())
                }.buttonStyle(.plain).help(url?.path ?? "点击选择文件夹")
                Button(url == nil ? "选择" : "更改", action: action)
                    .buttonStyle(PixelButton(texture: "wood", width: 96, height: 40))
                    .accessibilityLabel("选择" + title)
            }
        }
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

    private var frameworks: some View {
        HStack(spacing: 0) {
            Text("前置 Mod").font(.system(size: 16, weight: .bold))
            ForEach(FrameworkChoice.allCases, id: \.self) { choice in
                let on = model.selected.contains(choice.rawValue)
                Spacer()
                Toggle(isOn: Binding(get: { on }, set: { _ in model.toggle(choice) })) {
                    HStack(spacing: 7) {
                        Rectangle().fill(Farm.field).frame(width: 23, height: 23)
                            .overlay(Rectangle().strokeBorder(Farm.line, lineWidth: 2))
                            .overlay { if on { Farm.sprite("check", 21, 21) } }
                        Text(choice.title).font(.system(size: 15, weight: .semibold))
                    }.contentShape(Rectangle())
                }.toggleStyle(.button).buttonStyle(.plain).help(choice.note)
            }
        }.frame(height: 38)
    }

    private func prepare() {
        sheet = nil
        Task {
            await model.prepare()
            if model.failed { sheet = .environment }
        }
    }

    private var health: some View {
        let manualOnly = model.environment?.manual != nil &&
            model.environment?.missing.allSatisfy { $0.state == "manual" } == true
        return HStack(spacing: 12) {
            if model.checking || model.preparing { WorkingIndicator() }
            else if model.environment?.ready == true { Farm.sprite("check", 22, 22) }
            Text(model.environmentText).font(.system(size: 15, weight: .bold))
                .foregroundStyle(model.environment?.ready == true ? Farm.success : Farm.ink)
            Button("详情") { sheet = .environment }.buttonStyle(ActionLink())
                .disabled(model.environment == nil)
            Spacer(minLength: 4)
            Button("重新检测") { model.refresh() }.buttonStyle(ActionLink())
                .disabled(model.checking)
            Button(manualOnly ? "查看要求" : "一键补齐") {
                if manualOnly { sheet = .environment } else { prepare() }
            }.buttonStyle(PixelButton(texture: "wood", width: 118, height: 40))
                .help("下载缺失的公开依赖和勾选的前置 Mod。Apple 工具需单独安装。")
                .disabled(model.checking || model.environment?.ready == true)
        }.font(.system(size: 14))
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
            Text(model.offline ? "已内置打包工具，生成时无需联网。不选前置即可直接打包。如需缺少的前置，点「一键补齐」联网下载并校验。" : "仅下载缺少或校验失败的依赖与已勾选的前置 Mod，保存在构建缓存中。Apple 开发工具需另行安装并确认许可。")
                .fixedSize(horizontal: false, vertical: true)
            if model.environment?.manual?.id == "xcode" {
                Button(model.product == .ipa ? "打开 Apple 的 Xcode 下载页" : "请求安装命令行工具") {
                    model.handleAppleTools()
                }.buttonStyle(ActionLink())
            }
            if model.environment?.manual?.id == "cache" {
                Button("选择构建缓存") { model.choose("Cache") }.buttonStyle(ActionLink())
            }
        }.font(.system(size: 14))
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
                    Text("StarDuo  \(version)   ·   本机打包").fontWeight(.bold)
                } else {
                    Text(model.message).foregroundStyle(model.failed ? Farm.error : Farm.success)
                        .fontWeight(.semibold).lineLimit(2).help(model.message)
                }
                HStack(spacing: 12) {
                    if let file = model.result {
                        Button("在访达中显示") { NSWorkspace.shared.activateFileViewerSelecting([file]) }
                    }
                    if !model.details.isEmpty {
                        Button("查看构建记录") { sheet = .log }
                    } else if !model.running {
                        Text(model.offline ? "建议预留 4 GB" : "首次打包建议预留 15 GB")
                    }
                    if !model.running { Button("构建缓存") { sheet = .cache } }
                }.buttonStyle(ActionLink()).foregroundStyle(Farm.caption).font(.system(size: 13, weight: .medium))
            }.font(.system(size: 15)).frame(maxWidth: .infinity, minHeight: 62, alignment: .leading)
            if model.running {
                Button("停止") { stopping = true }.disabled(model.cancelling)
                    .buttonStyle(PixelButton(texture: "wood", width: 96, height: 40))
            } else {
                Button {
                    Task { await model.build() }
                } label: {
                    Text(model.result == nil ? "生成" + model.product.title : "再次生成")
                }.buttonStyle(PixelButton(texture: "go", width: 200, height: 52))
                    .keyboardShortcut(.defaultAction).disabled(!model.valid || model.checking || model.environment?.manual != nil || (model.offline && model.environment?.ready != true))
            }
        }
    }

    var body: some View {
        ZStack(alignment: .topLeading) {
            VStack(spacing: 0) {
                Farm.sprite("farm", 720, 600).frame(height: 150, alignment: .top).clipped()
                Farm.sprite("farm", 720, 676).frame(height: 518, alignment: .bottom).clipped()
            }
            Text("打包助手").font(.system(size: 17, weight: .heavy)).tracking(4)
                .shadow(color: Farm.field, radius: 0, y: 1)
                .frame(width: 160, height: 26).position(x: 360, y: 101)
            Farm.sprite("panel", 664, 492).position(x: 360, y: 396)
            VStack(spacing: 0) {
                Group {
                    choices
                    HStack(spacing: 10) {
                        if OfflineKit.bundled {
                            ForEach([true, false], id: \.self) { prebuilt in
                                let active = model.offline == prebuilt
                                Button {
                                    if !active { model.switchEngine() }
                                } label: {
                                    Text(prebuilt ? "离线模板" : "源码编译")
                                        .font(.system(size: 14, weight: .bold))
                                        .foregroundStyle(active ? Color.white : Farm.ink)
                                        .frame(width: 94, height: 28)
                                        .background(active ? Farm.success : Farm.field)
                                        .overlay(Rectangle().strokeBorder(active ? Farm.ink : Farm.line, lineWidth: 1))
                                        .contentShape(Rectangle())
                                }.buttonStyle(.plain).accessibilityAddTraits(active ? .isSelected : [])
                            }
                            Spacer()
                            Text(model.offline ? (model.product == .ipa ? "无需 Xcode · 完整 IPA 需自行签名" : "本地封装 · 解压后打开 Stardew.app") :
                                (model.product == .ipa ? "需要 Xcode · 游戏核心预编译" : "需要 Mac 开发工具 · 本机编译"))
                                .font(.system(size: 14, weight: .medium)).foregroundStyle(Farm.caption)
                        } else {
                            Text(model.product.note).foregroundStyle(Farm.caption).font(.system(size: 14, weight: .medium))
                        }
                    }.frame(height: OfflineKit.bundled ? 44 : 32)
                    DividerLine()
                    FolderRow(title: "Steam 游戏文件夹", icon: "folder", url: model.game,
                              note: model.gameNote, valid: model.valid) { model.choose("Game") }
                        .padding(.top, 10)
                    FolderRow(title: "保存到", icon: "chest", url: model.destination) { model.choose("Destination") }
                        .padding(.top, 10)
                    DividerLine().padding(.top, 14)
                    frameworks.padding(.top, 4)
                    health.padding(.top, 4)
                }.disabled(model.running)
                DividerLine().padding(.vertical, 10)
                footer
            }.frame(width: 608).padding(.top, 174).padding(.leading, 56)
            if dragging {
                Text("松开以选择游戏文件夹").font(.system(size: 19, weight: .bold))
                    .frame(width: 608, height: 184).background(Farm.field)
                    .overlay(Rectangle().strokeBorder(Farm.success, style: StrokeStyle(lineWidth: 3, dash: [8, 5])))
                    .position(x: 360, y: 360).allowsHitTesting(false)
            }
        }.frame(width: 720, height: 668)
        .foregroundStyle(Farm.ink).tint(Farm.success).preferredColorScheme(.light)
        .dropDestination(for: URL.self) { urls, _ in
            guard !model.running, urls.count == 1, let first = urls.first, first.isFileURL else { return false }
            model.select(first)
            return true
        } isTargeted: { dragging = $0 && !model.running }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            if model.environment?.manual?.id == "xcode" { model.refresh() }
        }
        .alert(model.preparing ? "停止补齐依赖？" : "停止本次打包？", isPresented: $stopping) {
            Button("继续", role: .cancel) {}
            Button("停止", role: .destructive) { model.cancel() }
        } message: { Text("已生成的安装包和游戏目录不会被删除。") }
        .sheet(item: $sheet) { page in
            VStack(alignment: .leading, spacing: 16) {
                Text(page == .cache ? "构建缓存" : page == .environment ? "环境详情" : "构建记录").font(.system(size: 20, weight: .bold))
                DividerLine()
                if page == .environment { environmentDetails }
                else if page == .cache {
                    FolderRow(title: "工具与依赖", icon: "chest", url: model.cache) { model.choose("Cache") }
                    Text(model.offline ? "离线工具在这里临时展开。退出助手后会清理本次展开的工具，下载过的前置保留在缓存里。" : "首次打包需要下载公开依赖。选择有足够空间的文件夹，后续打包可复用缓存。")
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
        window = NSWindow(contentRect: CGRect(origin: .zero, size: NSSize(width: 720, height: 668)),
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
        guard model?.running == true else { return true }
        let alert = NSAlert()
        alert.messageText = model.preparing ? "正在补齐依赖" : "正在打包"
        alert.informativeText = "请等待任务完成，或先在窗口里停止本次任务。"
        alert.runModal()
        return false
    }
}
