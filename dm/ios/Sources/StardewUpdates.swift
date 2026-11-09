// SPDX-License-Identifier: GPL-3.0-or-later
import CryptoKit
import SwiftUI
import UIKit

private struct StardewUpdateManifest: Decodable {
    struct Package: Decodable {
        let path: String
        let bytes: Int64
        let sha256: String
        let resourceID: String
    }

    let schema: Int
    let bundleIdentifier: String
    let build: String
    let notes: String
    let device: Package
    let simulator: Package?
}

private struct StardewUpdate {
    let build: String
    let notes: String
    let package: StardewUpdateManifest.Package
    let url: URL

    static let installedBuild = Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "0.0.0"

    private enum Failure: LocalizedError {
        case address, manifest, resources, package

        var errorDescription: String? {
            switch self {
            case .address: return "请输入有效的 HTTPS 更新清单地址。"
            case .manifest: return "更新清单无效，或没有适用于这台设备的更新包。"
            case .resources: return "更新包需要另一套游戏资源。请先取得配套资源包。"
            case .package: return "更新包的大小或校验值不符，请重新下载。"
            }
        }
    }

    private static func isAllowed(_ url: URL) -> Bool {
        guard let host = url.host, !host.isEmpty, url.user == nil, url.password == nil else { return false }
        if url.scheme == "https" { return true }
        #if targetEnvironment(simulator)
        return url.scheme == "http" && (host == "localhost" || host == "127.0.0.1")
        #else
        return false
        #endif
    }

    private static func version(_ value: String) -> [Int]? {
        let parts = value.split(separator: ".", omittingEmptySubsequences: false)
        let numbers = parts.compactMap { part -> Int? in
            guard !part.isEmpty, part.utf8.allSatisfy({ (48...57).contains($0) }) else { return nil }
            return Int(part)
        }
        return parts.count == 3 && numbers.count == 3 ? numbers : nil
    }

    private static func checkedURL(_ response: URLResponse) throws -> URL {
        guard let http = response as? HTTPURLResponse, http.statusCode == 200,
              let url = http.url, isAllowed(url) else { throw Failure.manifest }
        return url
    }

    static func check(_ address: String) async throws -> StardewUpdate? {
        guard let url = URL(string: address.trimmingCharacters(in: .whitespacesAndNewlines)), isAllowed(url) else {
            throw Failure.address
        }
        let request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 15)
        let (bytes, response) = try await URLSession.shared.bytes(for: request)
        let source = try checkedURL(response)
        var data = Data()
        for try await byte in bytes {
            guard data.count < 16_384 else { throw Failure.manifest }
            data.append(byte)
        }
        let manifest = try JSONDecoder().decode(StardewUpdateManifest.self, from: data)
        guard manifest.schema == 1, manifest.bundleIdentifier == Bundle.main.bundleIdentifier,
              let next = version(manifest.build), let current = version(installedBuild) else { throw Failure.manifest }
        guard current.lexicographicallyPrecedes(next) else { return nil }
        #if targetEnvironment(simulator)
        guard let package = manifest.simulator else { throw Failure.manifest }
        #else
        let package = manifest.device
        #endif
        guard let download = URL(string: package.path, relativeTo: source)?.absoluteURL, isAllowed(download),
              (1...536_870_912).contains(package.bytes), package.sha256.utf8.count == 64,
              package.sha256.utf8.allSatisfy({ (48...57).contains($0) || (97...102).contains($0) }) else {
            throw Failure.manifest
        }
        guard let requirements = Bundle.main.url(forResource: "resource-set", withExtension: "plist", subdirectory: "dm"),
              let plist = NSDictionary(contentsOf: requirements), plist["id"] as? String == package.resourceID else {
            throw Failure.resources
        }
        return StardewUpdate(build: manifest.build, notes: manifest.notes, package: package, url: download)
    }

    func download() async throws -> URL {
        let request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 45)
        let (temporary, response) = try await URLSession.shared.download(for: request)
        defer { try? FileManager.default.removeItem(at: temporary) }
        _ = try Self.checkedURL(response)
        let length = try temporary.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
        guard Int64(length) == package.bytes else { throw Failure.package }

        let file = try FileHandle(forReadingFrom: temporary)
        defer { try? file.close() }
        var hash = SHA256()
        while let block = try file.read(upToCount: 1_048_576), !block.isEmpty {
            try Task.checkCancellation()
            hash.update(data: block)
        }
        let digest = hash.finalize().map { String(format: "%02x", $0) }.joined()
        guard digest == package.sha256 else { throw Failure.package }

        let directory = URL.documentsDirectory.appending(path: "Stardew Updates", directoryHint: .isDirectory)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        #if targetEnvironment(simulator)
        let filename = "Stardew-Simulator-Update-\(build).zip"
        #else
        let filename = "Stardew-Update-\(build).ipa"
        #endif
        let destination = directory.appending(path: filename)
        if FileManager.default.fileExists(atPath: destination.path) {
            _ = try FileManager.default.replaceItemAt(destination, withItemAt: temporary)
        } else {
            try FileManager.default.moveItem(at: temporary, to: destination)
        }
        return destination
    }
}

struct StardewUpdateView: View {
    @Environment(\.dismiss) private var dismiss
    @AppStorage("DmStardewUpdateFeed") private var feed = ""
    @State private var candidate: StardewUpdate?
    @State private var downloaded: URL?
    @State private var status = ""
    @State private var operation: Task<Void, Never>?

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    LabeledContent("当前版本", value: StardewUpdate.installedBuild)
                    TextField("更新清单地址", text: $feed)
                        .textInputAutocapitalization(.never).autocorrectionDisabled().keyboardType(.URL)
                        .accessibilityLabel("更新清单地址")
                    Button("检查更新", action: check)
                        .disabled(operation != nil || feed.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                }
                if let candidate {
                    Section("可用版本 \(candidate.build)") {
                        if !candidate.notes.isEmpty { Text(candidate.notes) }
                        if let downloaded {
                            ShareLink(item: downloaded) { Label("导出更新包", systemImage: "square.and.arrow.up") }
                        } else {
                            Button("下载更新包") { download(candidate) }.disabled(operation != nil)
                        }
                        Text("更新包沿用已安装的游戏资源。下载后用原来的签名方式覆盖安装，可保留存档。")
                            .font(.footnote)
                    }
                }
                if operation != nil { ProgressView() }
                if !status.isEmpty { Text(status).accessibilityIdentifier("stardew.update.status") }
            }
            .navigationTitle("游戏更新")
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("完成") { dismiss() } } }
        }
        .onChange(of: feed) {
            operation?.cancel()
            operation = nil
            candidate = nil
            downloaded = nil
            status = ""
        }
        .onAppear { if !feed.isEmpty { check() } }
        .onDisappear { operation?.cancel(); operation = nil }
    }

    private func check() {
        guard operation == nil else { return }
        candidate = nil
        downloaded = nil
        status = ""
        let address = feed
        operation = Task { @MainActor in
            do {
                let result = try await StardewUpdate.check(address)
                guard !Task.isCancelled else { return }
                candidate = result
                status = result == nil ? "当前已是最新版本。" : "发现更新。"
            } catch {
                guard !Task.isCancelled else { return }
                status = error.localizedDescription
            }
            operation = nil
        }
    }

    private func download(_ update: StardewUpdate) {
        status = "正在下载更新包…"
        operation = Task { @MainActor in
            do {
                let file = try await update.download()
                guard !Task.isCancelled else { return }
                downloaded = file
                status = "下载完成，校验通过。"
            } catch {
                guard !Task.isCancelled else { return }
                status = error.localizedDescription
            }
            operation = nil
        }
    }
}

@_cdecl("dm_show_stardew_updates")
@MainActor func dmShowStardewUpdates(_ viewController: UnsafeMutableRawPointer) {
    let parent = Unmanaged<UIViewController>.fromOpaque(viewController).takeUnretainedValue()
    guard parent.presentedViewController == nil else { return }
    let host = GameHostingController(rootView: StardewUpdateView())
    host.orientationOwner = parent
    host.modalPresentationStyle = .pageSheet
    host.sheetPresentationController?.detents = [.large()]
    parent.present(host, animated: true)
}
