import AppKit
import CryptoKit
import Darwin
import Foundation

/// The only network entry point for updates is a click on the wooden version label.
enum BuilderUpdate {
    struct Failure: LocalizedError {
        let message: String
        init(_ message: String) { self.message = message }
        var errorDescription: String? { message }
    }

    struct Release: Decodable {
        struct Asset: Decodable {
            let name, state, browser_download_url: String
            let size: Int
            let digest: String?
        }
        let tag_name: String
        let draft, prerelease: Bool
        let body: String?
        let assets: [Asset]
    }

    struct Candidate {
        let version: String
        let summary: String
        let url: URL
        let size: Int
        let sha256: String
    }

    static let api = URL(string: "https://api.github.com/repos/Poshandka/StarDuo/releases/latest")!
    static let page = URL(string: "https://github.com/Poshandka/StarDuo/releases/latest")!
    private static let malformed = Failure("发布信息不完整，当前版本已保留。")

    static func numbers(_ text: String) throws -> [Int] {
        let parts = text.split(separator: ".", omittingEmptySubsequences: false)
        guard (2...4).contains(parts.count) else { throw malformed }
        var values = try parts.map { part -> Int in
            guard let n = Int(part), n >= 0, n <= 999999, String(n) == part else { throw malformed }
            return n
        }
        while values.count < 4 { values.append(0) }
        return values
    }

    static func parse(_ data: Data, installed: String) throws -> Candidate? {
        guard data.count <= 1_048_576,
              let release = try? JSONDecoder().decode(Release.self, from: data),
              !release.draft, !release.prerelease, release.tag_name.first == "v" else { throw malformed }
        let version = String(release.tag_name.dropFirst())
        guard try numbers(installed).lexicographicallyPrecedes(numbers(version)) else { return nil }
        let name = "StarDuo-\(version)-Mac-Universal.zip"
        let url = "https://github.com/Poshandka/StarDuo/releases/download/v\(version)/\(name)"
        let matches = release.assets.filter { $0.name == name }
        guard matches.count == 1, let asset = matches.first, asset.state == "uploaded",
              asset.browser_download_url == url, (1...536_870_912).contains(asset.size),
              let sha = asset.digest, sha.hasPrefix("sha256:"), sha.utf8.count == 71,
              sha.dropFirst(7).allSatisfy({ $0.isASCII && $0.isHexDigit }) else { throw malformed }
        let line = release.body?.split(whereSeparator: \.isNewline).first ?? ""
        return Candidate(version: version, summary: String(line.prefix(180)), url: URL(string: url)!,
                         size: asset.size, sha256: String(sha.dropFirst(7)).lowercased())
    }

    static func request(_ url: URL, timeout: TimeInterval) -> URLRequest {
        var request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: timeout)
        request.setValue("StarDuo-Builder", forHTTPHeaderField: "User-Agent")
        request.httpShouldHandleCookies = false
        return request
    }

    static func latest(installed: String) async throws -> Candidate? {
        // Do not spend an API request or fetch release notes for an up-to-date build.
        var head = request(page, timeout: 10)
        head.httpMethod = "HEAD"
        let prefix = "https://github.com/Poshandka/StarDuo/releases/tag/v"
        var advertised: String?
        if let (_, result) = try? await URLSession.shared.data(for: head),
           let http = result as? HTTPURLResponse, http.statusCode == 200,
           let destination = http.url?.absoluteString, destination.hasPrefix(prefix) {
            let tag = String(destination.dropFirst(prefix.count))
            if let candidate = try? numbers(tag) {
                if try !numbers(installed).lexicographicallyPrecedes(candidate) { return nil }
                advertised = tag
            }
        }
        var req = request(api, timeout: 12)
        req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        guard let (data, response) = try? await URLSession.shared.data(for: req),
              let http = response as? HTTPURLResponse, http.statusCode == 200, http.url == api else {
            if let tag = advertised {
                throw Failure("发现 v" + tag + "，暂时无法核对更新包，未替换当前版本。请稍后再试。")
            }
            throw Failure("暂时无法连接 GitHub 检查更新。仍可离线打包，请稍后再试。")
        }
        let release = try parse(data, installed: installed)
        if let tag = advertised, release?.version != tag { throw malformed }
        return release
    }

    static func verify(_ file: URL, candidate: Candidate) throws {
        let bytes = try Data(contentsOf: file, options: .mappedIfSafe)
        guard bytes.count == candidate.size,
              SHA256.hash(data: bytes).map({ String(format: "%02x", $0) }).joined() == candidate.sha256 else {
            throw Failure("更新包校验失败，当前版本已保留。")
        }
    }

    private static func run(_ tool: String, _ arguments: [String]) throws {
        let task = Process()
        task.executableURL = URL(fileURLWithPath: tool)
        task.arguments = arguments
        task.standardOutput = FileHandle.nullDevice
        task.standardError = FileHandle.nullDevice
        try task.run()
        task.waitUntilExit()
        guard task.terminationStatus == 0 else { throw Failure("更新包解压或签名校验失败。") }
    }

    static func unpack(_ file: URL, into stage: URL, candidate: Candidate) throws -> URL {
        try verify(file, candidate: candidate)
        try run("/usr/bin/ditto", ["-x", "-k", file.path, stage.path])
        let app = stage.appendingPathComponent("StarDuo Builder.app")
        let info = app.appendingPathComponent("Contents/Info.plist")
        guard try app.resourceValues(forKeys: [.isSymbolicLinkKey]).isSymbolicLink == false,
              let dictionary = try PropertyListSerialization.propertyList(from: Data(contentsOf: info),
                   options: [], format: nil) as? [String: Any],
              dictionary["CFBundleIdentifier"] as? String == "org.starduo.builder.mac",
              dictionary["CFBundleExecutable"] as? String == "StarDuoBuilder",
              dictionary["CFBundleShortVersionString"] as? String == candidate.version,
              let minimum = dictionary["LSMinimumSystemVersion"] as? String,
              try !numbers(ProcessInfo.processInfo.operatingSystemVersion.numeric).lexicographicallyPrecedes(numbers(minimum))
              else { throw Failure("安装包版本或系统要求不匹配。") }
        try run("/usr/bin/codesign", ["--verify", "--strict", "--deep", app.path])
        return app
    }

    // Both paths are on the same volume. A failed swap never removes the old
    // bundle. Keep the old one until Launch Services accepts the new instance.
    static func swap(_ current: URL, _ next: URL) throws {
        if renamex_np(current.path, next.path, UInt32(RENAME_SWAP)) != 0 {
            throw Failure("当前位置不支持替换，请将助手放在可写的本机文件夹中。")
        }
    }

    @MainActor static func install(_ candidate: Candidate) async throws {
        let current = Bundle.main.bundleURL
        let manager = FileManager.default
        guard Bundle.main.bundleIdentifier == "org.starduo.builder.mac", current.pathExtension == "app",
              !current.path.contains("/AppTranslocation/"), !current.path.hasPrefix("/Volumes/Preboot/"),
              manager.isWritableFile(atPath: current.deletingLastPathComponent().path) else {
            throw Failure("请先将助手移到可写的文件夹中，重新打开后再试。")
        }
        let stage = current.deletingLastPathComponent().appendingPathComponent(".StarDuo-Update-" + UUID().uuidString)
        try manager.createDirectory(at: stage, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
        var cleanup = true
        defer { if cleanup { try? manager.removeItem(at: stage) } }
        guard let (archive, response) = try? await URLSession.shared.download(for: request(candidate.url, timeout: 120)) else {
            throw Failure("未能下载完整更新包，原版已保留。请检查网络和可用空间后再试。")
        }
        defer { try? manager.removeItem(at: archive) }
        guard let http = response as? HTTPURLResponse, http.statusCode == 200,
              http.url?.scheme == "https", let host = http.url?.host,
              ["github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com"].contains(host)
              else { throw Failure("GitHub 下载未完成，请检查网络。") }
        let next = try await Task.detached {
            try unpack(archive, into: stage, candidate: candidate)
        }.value
        try swap(current, next)
        cleanup = false
        do {
            let config = NSWorkspace.OpenConfiguration()
            config.createsNewApplicationInstance = true
            _ = try await NSWorkspace.shared.openApplication(at: current, configuration: config)
        } catch {
            do { try swap(current, next); cleanup = true }
            catch { throw Failure("重启失败，旧版保存在 " + next.path) }
            throw Failure("新版启动失败，已恢复原版。")
        }
        // Keep a recoverable copy outside the app until the user removes it.
        try? manager.trashItem(at: next, resultingItemURL: nil)
        try? manager.removeItem(at: stage.appendingPathComponent(".DS_Store"))
        try? manager.removeItemIfEmpty(at: stage)
    }
}

private extension OperatingSystemVersion {
    var numeric: String { "\(majorVersion).\(minorVersion).\(patchVersion)" }
}

private extension FileManager {
    func removeItemIfEmpty(at url: URL) throws {
        if try contentsOfDirectory(atPath: url.path).isEmpty { try removeItem(at: url) }
    }
}
