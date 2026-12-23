import AppKit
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
        if manual?.id == "integrity" { return "助手校验失败" }
        if let manual { return manual.label + " 需处理" }
        return "待补齐 \(missing.count) 项"
    }
}

enum BuilderPython {
    #if arch(arm64)
    static let architecture = "arm64"
    #else
    static let architecture = "x86_64"
    #endif
    struct Failure: LocalizedError {
        let text: String
        init(_ text: String) { self.text = text }
        var errorDescription: String? { text }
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
