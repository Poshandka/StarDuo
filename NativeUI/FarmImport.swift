import Foundation
import Darwin

enum FarmSaveImport {
    enum Failure: LocalizedError {
        case chooseFarm, incomplete, selectPair, mismatched, invalid(String), newer(String, String), exists(String)

        var errorDescription: String? {
            switch self {
            case .chooseFarm:
                return "请选择名称以「_数字」结尾的角色文件夹，里面应有同名主存档和 SaveGameInfo。"
            case .incomplete:
                return "这个文件夹缺少主存档或 SaveGameInfo。请从 Steam 或原版游戏复制完整的角色文件夹。"
            case .selectPair:
                return "请同时选择同一农场的两个文件：名称以「_数字」结尾的主存档和 SaveGameInfo。也可以返回选择整个角色文件夹。"
            case .mismatched:
                return "所选主存档和 SaveGameInfo 属于不同的角色，请从同一份 Steam 存档重新选择。"
            case .invalid(let file):
                return "无法读取存档文件「\(file)」。请从原版重新选择完整的角色文件夹。"
            case .newer(let saved, let supported):
                return "这个农场使用游戏版本 \(saved)，当前支持到 \(supported)。"
            case .exists(let slot):
                return "本机已有存档「\(slot)」，已保留现有进度。可以在游戏标题页点「加载」查看。"
            }
        }
    }

    // Only the two standard overnight files are shared by the mobile and PC games.
    static func copy(from folder: URL, to saves: URL, gameVersion: String) throws -> String {
        let granted = folder.startAccessingSecurityScopedResource()
        defer { if granted { folder.stopAccessingSecurityScopedResource() } }
        let names = try coordinatedRead(folder) { directory in
            try FileManager.default.contentsOfDirectory(at: directory, includingPropertiesForKeys: [.isRegularFileKey],
                                                        options: [.skipsHiddenFiles]).compactMap { entry -> String? in
                let name = entry.lastPathComponent
                guard name == "SaveGameInfo" || isSlotName(name) else { return nil }
                return try entry.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile == true ? name : nil
            }
        }
        guard names.contains("SaveGameInfo") else {
            throw names.isEmpty && !isSlotName(folder.lastPathComponent) ? Failure.chooseFarm : Failure.incomplete
        }
        guard names.count == 2, let slot = names.first(where: isSlotName) else { throw Failure.incomplete }
        return try install(main: folder.appendingPathComponent(slot), info: folder.appendingPathComponent("SaveGameInfo"),
                           to: saves, gameVersion: gameVersion)
    }

    static func copy(files selection: [URL], to saves: URL, gameVersion: String) throws -> String {
        guard selection.count == 2, let main = selection.first(where: { isSlotName($0.lastPathComponent) }),
              let info = selection.first(where: { $0.lastPathComponent == "SaveGameInfo" }) else { throw Failure.selectPair }
        // A Files provider can grant access to the selected file alone. Keep both grants while copying.
        let scoped = selection.filter { $0.startAccessingSecurityScopedResource() }
        defer { scoped.forEach { $0.stopAccessingSecurityScopedResource() } }
        return try install(main: main, info: info, to: saves, gameVersion: gameVersion)
    }

    private static func install(main: URL, info: URL, to saves: URL, gameVersion: String) throws -> String {
        let files = FileManager.default
        let slot = main.lastPathComponent
        let destination = saves.appendingPathComponent(slot, isDirectory: true)
        guard !files.fileExists(atPath: destination.path) else { throw Failure.exists(slot) }
        try files.createDirectory(at: saves, withIntermediateDirectories: true)
        let temporary = try files.url(for: .itemReplacementDirectory, in: .userDomainMask,
                                      appropriateFor: saves, create: true)
        defer { try? files.removeItem(at: temporary) }
        let staged = temporary.appendingPathComponent("Farm", isDirectory: true)
        try files.createDirectory(at: staged, withIntermediateDirectories: false)

        var mainFarmerID: String?
        for (source, root) in [(main, "SaveGame"), (info, "Farmer")] {
            let target = staged.appendingPathComponent(source.lastPathComponent)
            try coordinatedRead(source) { readable in
                let values = try readable.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
                guard values.isRegularFile == true, values.isSymbolicLink != true else {
                    throw Failure.invalid(source.lastPathComponent)
                }
                try files.copyItem(at: readable, to: target)
            }
            let header = SaveXMLHeader(requiredChild: root == "SaveGame" ? "player" : "name")
            guard let parser = XMLParser(contentsOf: target) else { throw Failure.invalid(target.lastPathComponent) }
            parser.delegate = header
            parser.externalEntityResolvingPolicy = .never
            guard parser.parse(), parser.parserError == nil, header.root == root, header.hasRequiredChild else {
                throw Failure.invalid(target.lastPathComponent)
            }
            if root == "SaveGame" {
                mainFarmerID = header.farmerID
            } else if let mainFarmerID, let infoID = header.farmerID, mainFarmerID != infoID {
                throw Failure.mismatched
            }
            // Mobile builds may add a fourth, platform-specific version component.
            if let saved = contentVersion(header.gameVersion), let supported = contentVersion(gameVersion),
               supported.lexicographicallyPrecedes(saved) {
                throw Failure.newer(header.gameVersion, gameVersion)
            }
        }

        // Publish both validated files together, even if two imports race for the same slot.
        guard renamex_np(staged.path, destination.path, UInt32(RENAME_EXCL)) == 0 else {
            let code = errno
            if code == EEXIST { throw Failure.exists(slot) }
            throw NSError(domain: NSPOSIXErrorDomain, code: Int(code))
        }
        return slot
    }

    private static func isSlotName(_ name: String) -> Bool {
        guard let split = name.lastIndex(of: "_") else { return false }
        return UInt64(name[name.index(after: split)...]) != nil
    }

    private static func contentVersion(_ text: String) -> [Int]? {
        let parts = text.split(separator: ".").prefix(3)
        let numbers = parts.compactMap { Int($0) }
        guard !numbers.isEmpty, numbers.count == parts.count else { return nil }
        return numbers + Array(repeating: 0, count: 3 - numbers.count)
    }

    private static func coordinatedRead<T>(_ url: URL, _ read: (URL) throws -> T) throws -> T {
        var coordinationError: NSError?
        var result: Result<T, Error>?
        NSFileCoordinator().coordinate(readingItemAt: url, options: .withoutChanges, error: &coordinationError) { actual in
            result = Result { try read(actual) }
        }
        if let coordinationError { throw coordinationError }
        guard let result else { throw Failure.invalid(url.lastPathComponent) }
        return try result.get()
    }
}

private final class SaveXMLHeader: NSObject, XMLParserDelegate {
    private(set) var root = ""
    private(set) var gameVersion = ""
    private(set) var hasRequiredChild = false
    private let requiredChild: String
    private var depth = 0
    private var readingVersion = false
    private var inPlayer = false
    private var readingID = false
    private(set) var farmerID: String?

    init(requiredChild: String) { self.requiredChild = requiredChild }

    func parser(_ parser: XMLParser, didStartElement element: String, namespaceURI: String?,
                qualifiedName: String?, attributes: [String: String] = [:]) {
        depth += 1
        if depth == 1 { root = element }
        if depth == 2 && element == requiredChild { hasRequiredChild = true }
        if depth == 2 && element == "gameVersion" { readingVersion = true }
        if depth == 2 && element == "player" { inPlayer = true }
        if (root == "Farmer" && depth == 2 || inPlayer && depth == 3) && element == "UniqueMultiplayerID" {
            readingID = true
            farmerID = ""
        }
    }

    func parser(_ parser: XMLParser, foundCharacters text: String) {
        if readingVersion { gameVersion += text }
        if readingID { farmerID?.append(text) }
    }

    func parser(_ parser: XMLParser, didEndElement element: String, namespaceURI: String?, qualifiedName: String?) {
        if depth == 2 && readingVersion {
            readingVersion = false
            gameVersion = gameVersion.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        if readingID && element == "UniqueMultiplayerID" {
            readingID = false
            farmerID = farmerID?.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        if depth == 2 && element == "player" { inPlayer = false }
        depth -= 1
    }
}
