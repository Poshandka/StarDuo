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

    private static func imageName(_ version: String) -> String {
        "StarDuo-\(version)-Mac-Universal.dmg"
    }

    private static func imageURL(_ version: String) -> URL {
        // version has already passed numbers(). Never take a download URL from HTML.
        URL(string: "https://github.com/Poshandka/StarDuo/releases/download/v\(version)/\(imageName(version))")!
    }

    private static func candidate(_ version: String, summary: String, size: Int, digest: String?) throws -> Candidate {
        guard (1...536_870_912).contains(size),
              let digest, digest.hasPrefix("sha256:"), digest.utf8.count == 71,
              digest.dropFirst(7).allSatisfy({ $0.isASCII && $0.isHexDigit }) else { throw malformed }
        return Candidate(version: version, summary: summary, url: imageURL(version),
                         size: size, sha256: String(digest.dropFirst(7)).lowercased())
    }

    static func parse(_ data: Data, installed: String) throws -> Candidate? {
        guard data.count <= 1_048_576,
              let release = try? JSONDecoder().decode(Release.self, from: data),
              !release.draft, !release.prerelease, release.tag_name.first == "v" else { throw malformed }
        let version = String(release.tag_name.dropFirst())
        guard try numbers(installed).lexicographicallyPrecedes(numbers(version)) else { return nil }
        let matches = release.assets.filter { $0.name == imageName(version) }
        guard matches.count == 1, let asset = matches.first, asset.state == "uploaded",
              asset.browser_download_url == imageURL(version).absoluteString else { throw malformed }
        let line = release.body?.split(whereSeparator: \.isNewline).first ?? ""
        return try candidate(version, summary: String(line.prefix(180)), size: asset.size, digest: asset.digest)
    }

    private static func isAssetResponse(_ response: URLResponse) -> Bool {
        guard let http = response as? HTTPURLResponse, http.statusCode == 200,
              http.url?.scheme == "https", let host = http.url?.host else { return false }
        return ["github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com"].contains(host)
    }

    // Only the GitHub-generated asset list, never release notes or links in user content.
    // A change in the markup must fail closed rather than skipping the digest check.
    static func publishedDigest(_ data: Data, version: String) throws -> String {
        _ = try numbers(version)
        guard data.count <= 1_048_576, let html = String(data: data, encoding: .utf8) else { throw malformed }
        let link = "href=\"\(imageURL(version).path)\""
        let rows = html.components(separatedBy: "</li>").filter { $0.contains(link) }
        guard rows.count == 1, let row = rows.first, row.components(separatedBy: link).count == 2 else { throw malformed }
        let label = "aria-label=\"Copy to clipboard digest for \(imageName(version))\""
        let buttons = row.components(separatedBy: "<clipboard-copy ").dropFirst()
            .map { $0.prefix(while: { $0 != ">" }) }.filter { $0.contains(label) }
        guard buttons.count == 1, let button = buttons.first,
              let start = button.range(of: " value=\"")?.upperBound,
              let end = button[start...].firstIndex(of: "\"") else { throw malformed }
        let digest = String(button[start..<end])
        guard row.contains(">\(digest)</span>") else { throw malformed }
        return digest
    }

    private static func publishedImage(_ version: String) async throws -> Candidate {
        let list = URL(string: "https://github.com/Poshandka/StarDuo/releases/expanded_assets/v\(version)")!
        var req = request(list, timeout: 12)
        req.setValue("en", forHTTPHeaderField: "Accept-Language")
        let (data, response) = try await URLSession.shared.data(for: req)
        guard let http = response as? HTTPURLResponse, http.statusCode == 200, http.url == list else { throw malformed }
        let digest = try publishedDigest(data, version: version)
        var head = request(imageURL(version), timeout: 12)
        head.httpMethod = "HEAD"
        let (_, file) = try await URLSession.shared.data(for: head)
        guard isAssetResponse(file), let size = Int(exactly: file.expectedContentLength) else { throw malformed }
        return try candidate(version, summary: "Mac 通用版打包助手", size: size, digest: digest)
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
        let result = try? await URLSession.shared.data(for: req)
        // Only use the public list for a version independently announced as latest.
        // Invalid metadata, missing assets and mismatched versions are never retried this way.
        if let tag = advertised, let http = result?.1 as? HTTPURLResponse, http.url == api,
           http.statusCode == 429 || (http.statusCode == 403 && http.value(forHTTPHeaderField: "X-RateLimit-Remaining") == "0"),
           let image = try? await publishedImage(tag) { return image }
        guard let (data, response) = result,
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

    private static func run(_ tool: String, _ arguments: [String], _ error: String, output: Bool = false) throws -> Data {
        let task = Process()
        task.executableURL = URL(fileURLWithPath: tool)
        task.arguments = arguments
        task.standardInput = FileHandle.nullDevice
        let pipe = Pipe()
        if output { task.standardOutput = pipe } else { task.standardOutput = FileHandle.nullDevice }
        task.standardError = FileHandle.nullDevice
        try task.run()
        let data = output ? pipe.fileHandleForReading.readDataToEndOfFile() : Data()
        task.waitUntilExit()
        guard task.terminationReason == .exit, task.terminationStatus == 0 else { throw Failure(error) }
        return data
    }

    private struct Attachment: Decodable {
        struct Entity: Decodable {
            let device: String
            let mount: String?
            enum CodingKeys: String, CodingKey { case device = "dev-entry", mount = "mount-point" }
        }
        let entities: [Entity]
        enum CodingKeys: String, CodingKey { case entities = "system-entities" }
    }

    private static func detach(_ device: String) throws {
        let message = "暂时无法推出更新磁盘，请在访达中推出后重试。原版已保留。"
        for attempt in 0..<3 {
            do {
                _ = try run("/usr/bin/hdiutil", ["detach", device], message)
                return
            } catch {
                if attempt == 2 { throw error }
                Thread.sleep(forTimeInterval: 0.3)
            }
        }
    }

    private static func copyApplication(from volume: URL, into stage: URL, version: String) throws -> URL {
        let source = volume.appendingPathComponent("StarDuo Builder.app")
        let app = stage.appendingPathComponent(source.lastPathComponent)
        let fs = FileManager.default
        let invalid = Failure("DMG 内的打包助手不完整，当前版本已保留。")
        guard try volume.resourceValues(forKeys: [.volumeIsReadOnlyKey]).volumeIsReadOnly == true,
              let attributes = try? fs.attributesOfItem(atPath: source.path),
              attributes[.type] as? FileAttributeType == .typeDirectory,
              !fs.fileExists(atPath: app.path) else { throw invalid }
        // The public bundle contains only ordinary files and folders. Never follow the
        // installer's Applications link or accept redirected paths inside the app.
        var directories = [source]
        while let directory = directories.popLast() {
            let children = try fs.contentsOfDirectory(at: directory, includingPropertiesForKeys: [.fileResourceTypeKey])
            for child in children {
                switch try child.resourceValues(forKeys: [.fileResourceTypeKey]).fileResourceType {
                case .directory: directories.append(child)
                case .regular: continue
                default: throw invalid
                }
            }
        }
        try fs.copyItem(at: source, to: app)
        let info = app.appendingPathComponent("Contents/Info.plist")
        guard let data = try? Data(contentsOf: info),
              let dictionary = try? PropertyListSerialization.propertyList(from: data, options: [], format: nil) as? [String: Any],
              dictionary["CFBundleIdentifier"] as? String == "org.starduo.builder.mac",
              dictionary["CFBundleExecutable"] as? String == "StarDuoBuilder",
              fs.isExecutableFile(atPath: app.appendingPathComponent("Contents/MacOS/StarDuoBuilder").path),
              dictionary["CFBundleShortVersionString"] as? String == version,
              let minimum = dictionary["LSMinimumSystemVersion"] as? String,
              try !numbers(ProcessInfo.processInfo.operatingSystemVersion.numeric).lexicographicallyPrecedes(numbers(minimum))
              else { throw Failure("安装包版本或系统要求不匹配。") }
        _ = try run("/usr/bin/codesign", ["--verify", "--strict", "--deep", "--all-architectures", app.path],
                    "新版助手签名校验失败，当前版本已保留。")
        return app
    }

    static func unpack(_ file: URL, into stage: URL, candidate: Candidate) throws -> URL {
        try verify(file, candidate: candidate)
        let failure = "无法打开更新磁盘映像，当前版本已保留。"
        // Use the mount returned by this invocation. The installer may already be open
        // in Finder, and external app directories need not support nested mount points.
        let output = try run("/usr/bin/hdiutil", ["attach", "-readonly", "-nobrowse", "-noautoopen",
                                                 "-verify", "-plist", file.path], failure, output: true)
        let entities = try PropertyListDecoder().decode(Attachment.self, from: output).entities
        let mounts = entities.filter { $0.mount != nil }
        guard let device = entities.first(where: { $0.device.wholeMatch(of: #/\/dev\/disk[0-9]+/#) != nil })?.device
                ?? mounts.first?.device else { throw Failure(failure) }
        let app: URL
        do {
            guard mounts.count == 1, let mount = mounts.first?.mount,
                  URL(fileURLWithPath: mount).deletingLastPathComponent().path == "/Volumes" else { throw Failure(failure) }
            // Release Foundation's directory handles before ejecting, even on invalid bundles.
            app = try autoreleasepool {
                try copyApplication(from: URL(fileURLWithPath: mount), into: stage, version: candidate.version)
            }
        } catch {
            try detach(device)
            throw error
        }
        try detach(device)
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
        guard let identity = try current.resourceValues(forKeys: [.fileResourceIdentifierKey]).fileResourceIdentifier else {
            throw Failure("无法确认助手的安装位置，请重新打开后再试。")
        }
        guard let (archive, response) = try? await URLSession.shared.download(for: request(candidate.url, timeout: 120)) else {
            throw Failure("未能下载完整更新包，原版已保留。请检查网络和可用空间后再试。")
        }
        defer { try? manager.removeItem(at: archive) }
        guard isAssetResponse(response) else { throw Failure("GitHub 下载未完成，请检查网络。") }
        try await apply(archive, candidate: candidate, over: current, identity: identity) { installed in
            let config = NSWorkspace.OpenConfiguration()
            config.createsNewApplicationInstance = true
            _ = try await NSWorkspace.shared.openApplication(at: installed, configuration: config)
        }
    }

    // Take ownership of the downloaded file. Staging beside the installed bundle
    // allows a single atomic swap even when the download cache is on another disk.
    @MainActor static func apply(_ archive: URL, candidate: Candidate, over current: URL,
                                 identity: NSObjectProtocol,
                                 launch: (URL) async throws -> Void) async throws {
        let manager = FileManager.default
        let stage = current.deletingLastPathComponent().appendingPathComponent(".StarDuo-Update-" + UUID().uuidString)
        try manager.createDirectory(at: stage, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
        var cleanup = true
        defer { if cleanup { try? manager.removeItem(at: stage) } }
        let next = try await Task.detached {
            let image = stage.appendingPathComponent("Update.dmg")
            try FileManager.default.moveItem(at: archive, to: image)
            defer { try? FileManager.default.removeItem(at: image) }
            return try unpack(image, into: stage, candidate: candidate)
        }.value
        guard identity.isEqual(try URL(fileURLWithPath: current.path).resourceValues(forKeys: [.fileResourceIdentifierKey]).fileResourceIdentifier) else {
            throw Failure("安装位置在更新时发生变化，请重新打开助手后重试。")
        }
        try swap(current, next)
        cleanup = false
        do {
            try await launch(current)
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
