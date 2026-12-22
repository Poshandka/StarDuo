import AppKit
import CryptoKit
import Foundation

enum FrameworkChoice: String, CaseIterable {
    case cp, spacecore, gmcm
    var title: String {
        switch self {
        case .cp: return "Content Patcher"
        case .spacecore: return "SpaceCore"
        case .gmcm: return "GMCM"
        }
    }
    var note: String {
        switch self {
        case .cp: return "Content Patcher 2.9.1 · 加载换装、地图等内容包"
        case .spacecore: return "SpaceCore 1.28.4 · 为部分大型 Mod 提供扩展功能"
        case .gmcm: return "Generic Mod Config Menu 1.16.0 · 在游戏内调整 Mod 选项"
        }
    }
    static func keys(_ selected: Set<String>) -> String {
        let ids = allCases.map(\.rawValue).filter(selected.contains)
        return ids.isEmpty ? "none" : ids.joined(separator: ",")
    }
}

struct EnvironmentRow: Decodable, Identifiable {
    let id, label, state, detail: String
    var ok: Bool { state == "ready" }
}

struct EnvironmentCheck: Decodable {
    let ready: Bool
    let items: [EnvironmentRow]
    var missing: [EnvironmentRow] { items.filter { !$0.ok } }
    var manual: EnvironmentRow? { missing.first { $0.state == "manual" } }
    var summary: String {
        if ready { return "环境已就绪" }
        if let manual { return manual.label + " 需处理" }
        return "待补齐 \(missing.count) 项"
    }
}

// Use a native local installation first. The fallback is confined to the chosen cache.
// Its archive is pinned with the rest of the public build inputs, never part of the game.
enum BuilderPython {
    #if arch(arm64)
    static let architecture = "arm64"
    static let pinName = "python-macos-aarch64"
    #else
    static let architecture = "x86_64"
    static let pinName = "python-macos-x86_64"
    #endif
    struct Failure: LocalizedError {
        let text: String
        init(_ text: String) { self.text = text }
        var errorDescription: String? { text }
    }
    struct Pin {
        let url: String
        let digest: String
        var key: String { pinName + "-" + digest.prefix(16) }
        func folder(_ cache: URL) -> URL { cache.appendingPathComponent("tools/" + key) }
    }
    static func pin() throws -> Pin {
        guard let path = Bundle.main.url(forResource: "dependencies", withExtension: "json"),
              let data = try? Data(contentsOf: path),
              let table = try? JSONDecoder().decode([String:[String]].self, from: data),
              let values = table[pinName], values.count == 2, values[1].count == 64,
              values[1].allSatisfy(\.isHexDigit), values[0].hasPrefix("https://") else {
            throw Failure("助手缺少 Python 校验信息，请重新解压。")
        }
        return Pin(url: values[0], digest: values[1])
    }

    static func compatible(_ candidate: URL) -> Bool {
        guard FileManager.default.isExecutableFile(atPath: candidate.path) else { return false }
        let task = Process()
        task.executableURL = candidate
        task.arguments = ["-IB", "-c", "import sys,platform,hashlib,zipfile,ssl;sys.exit(0 if sys.version_info>=(3,12) and platform.machine()=='\(architecture)' else 1)"]
        task.standardOutput = FileHandle.nullDevice
        task.standardError = FileHandle.nullDevice
        do {
            try task.run()
            task.waitUntilExit()
            return task.terminationStatus == 0
        } catch { return false }
    }

    static func locate(cache: URL) -> URL? {
        let versions = "/Library/Frameworks/Python.framework/Versions"
        var folders = ["/opt/homebrew/bin", "/usr/local/bin", versions + "/Current/bin"]
        for name in ((try? FileManager.default.contentsOfDirectory(atPath: versions)) ?? []).sorted().reversed()
            where name.hasPrefix("3.") { folders.append(versions + "/" + name + "/bin") }
        if let pin = try? pin() { folders.append(pin.folder(cache).appendingPathComponent("bin").path) }
        return folders.lazy.map { URL(fileURLWithPath: $0).appendingPathComponent("python3") }
            .first(where: compatible)
    }

    // Run trusted tools on a worker thread. A cancellation never promotes a partial tree.
    static func provision(cache: URL) async throws -> URL {
        let pin = try pin()
        let fm = FileManager.default
        let target = pin.folder(cache)
        let tmp = target.deletingLastPathComponent().appendingPathComponent(".setup-" + UUID().uuidString)
        try fm.createDirectory(at: tmp, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: tmp) }
        let tar = tmp.appendingPathComponent("runtime.tar.gz")
        try await utility("/usr/bin/curl", ["-q", "--fail", "--location", "--silent",
            "--retry", "2", "--connect-timeout", "20", "--max-time", "300",
            "--max-filesize", "67108864", "--proto", "=https", "--proto-redir", "=https",
            "--output", tar.path, pin.url], failure: "下载 Python 未完成，请检查网络并重试。")
        return try await install(pin: pin, tar: tar, work: tmp, cache: cache)
    }

    static func install(pin: Pin, tar: URL, work: URL, cache: URL) async throws -> URL {
        let digest = SHA256.hash(data: try Data(contentsOf: tar, options: .mappedIfSafe))
            .map { String(format: "%02x", $0) }.joined()
        guard digest == pin.digest else { throw Failure("Python 下载校验未通过，未安装。") }
        try Task.checkCancellation()
        try await utility("/usr/bin/tar", ["-xzf", tar.path, "-C", work.path],
                          failure: "Python 解压失败，请检查缓存位置和磁盘空间。")
        let fm = FileManager.default
        let source = work.appendingPathComponent("python")
        let target = pin.folder(cache)
        let executable = target.appendingPathComponent("bin/python3")
        guard compatible(source.appendingPathComponent("bin/python3")) else {
            throw Failure("下载的 Python 无法运行，请检查缓存位置。")
        }
        try Task.checkCancellation()
        if compatible(executable) { return executable }
        if fm.fileExists(atPath: target.path) {
            // Preserve a damaged cache for recovery instead of overwriting unrelated files.
            let backup = target.appendingPathExtension("incomplete-" + UUID().uuidString)
            try fm.moveItem(at: target, to: backup)
        }
        try fm.moveItem(at: source, to: target)
        guard compatible(executable) else { throw Failure("Python 运行环境验证失败。") }
        return executable
    }

    static func utility(_ command: String, _ args: [String], failure: String) async throws {
        try Task.checkCancellation()
        let process = Process()
        process.executableURL = URL(fileURLWithPath: command)
        process.arguments = args
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        process.standardInput = FileHandle.nullDevice
        try process.run()
        try await withTaskCancellationHandler {
            process.waitUntilExit()
            try Task.checkCancellation()
            guard process.terminationStatus == 0 else { throw Failure(failure) }
        } onCancel: {
            if process.isRunning { process.terminate() }
        }
    }
}
