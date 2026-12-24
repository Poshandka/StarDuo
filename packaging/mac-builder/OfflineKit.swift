import Foundation
import CryptoKit

/// Unpack only this CPU's tools. Each launch owns a new private directory;
/// never run tools left behind by another copy or a previously interrupted install.
@MainActor
final class OfflineKit {
    struct IntegrityFailure: LocalizedError {
        var errorDescription: String? {
            "助手文件缺失、损坏或签名校验失败。已停止加载工具。请核对原始 DMG 或 ZIP 的 SHA-256，再将完整的 App 拷贝到新文件夹。"
        }
    }

    private var preparation: Task<URL, Error>?
    private var session: URL?

    func close() {
        preparation?.cancel()
        preparation = nil
        if let session {
            self.session = nil
            try? FileManager.default.removeItem(at: session)
        }
    }

    func open(cache: URL) async throws -> URL {
        if let task = preparation { return try await task.value }
        guard let resource = Bundle.main.resourceURL?.appendingPathComponent("Offline"),
              let pin = Bundle.main.object(forInfoDictionaryKey: "OfflineKitIndexSHA256") as? String else {
            throw IntegrityFailure()
        }
        let bundle = Bundle.main.bundleURL
        let stage = cache.appendingPathComponent(".offline-" + UUID().uuidString, isDirectory: true)
        session = stage
        let task = Task.detached(priority: .userInitiated) {
            do {
                let fm = FileManager.default
                try Task.checkCancellation()
                // Validate sealed resources (including offline.py, naming.py and
                // Source.zip) once per session, before running any bundled tool.
                // The ad hoc signature detects damage, not publisher identity.
                do {
                    try await BuilderPython.utility("/usr/bin/codesign", [
                        "--verify", "--strict", "--deep", "--all-architectures", bundle.path
                    ], failure: "助手签名校验失败。")
                } catch {
                    try Task.checkCancellation()
                    throw IntegrityFailure()
                }
                try fm.createDirectory(at: cache, withIntermediateDirectories: true)
                try fm.createDirectory(at: stage, withIntermediateDirectories: false,
                                       attributes: [.posixPermissions: 0o700])
                let data = try Data(contentsOf: resource.appendingPathComponent("index.json"))
                guard OfflineKit.digest(data) == pin else { throw IntegrityFailure() }
                let checks = try JSONDecoder().decode([String:String].self, from: data)
                for name in ["common", BuilderPython.architecture] {
                    try Task.checkCancellation()
                    let archive = resource.appendingPathComponent(name + ".tar.xz")
                    guard try OfflineKit.digest(Data(contentsOf: archive, options: .mappedIfSafe)) == checks[name] else {
                        throw IntegrityFailure()
                    }
                    try await BuilderPython.utility("/usr/bin/tar", ["-xJf", archive.path, "-C", stage.path],
                        failure: "离线组件展开失败，请检查构建缓存和剩余磁盘空间。")
                }
                try Task.checkCancellation()
                let identityData = try Data(contentsOf: stage.appendingPathComponent("local/StarDuoBuild.json"))
                guard let identity = try JSONSerialization.jsonObject(with: identityData) as? [String: Any],
                      let sourceId = Bundle.main.object(forInfoDictionaryKey: "StarDuoSourceId") as? String,
                      identity["sourceId"] as? String == sourceId else { throw IntegrityFailure() }
                guard BuilderPython.compatible(stage.appendingPathComponent("python/bin/python3")) else {
                    throw BuilderPython.Failure("内置 Python 无法运行，请选择允许执行程序的本机缓存目录。")
                }
                return stage
            } catch {
                try? FileManager.default.removeItem(at: stage)
                throw error
            }
        }
        preparation = task
        do { return try await task.value }
        catch {
            if session == stage { preparation = nil; session = nil }
            throw error
        }
    }

    nonisolated private static func digest(_ data: Data) -> String {
        SHA256.hash(data: data).map { String(format:"%02x",$0) }.joined()
    }
}
