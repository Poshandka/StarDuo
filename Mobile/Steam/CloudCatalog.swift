import Foundation

// A snapshot always represents a complete manifest, including tombstones and unrelated files.
// Paths are Steam identifiers. Only a validated slot component may become a local name.
struct CloudCatalog: Equatable, Sendable {
    static let defaultRoot = "%WinAppDataRoaming%StardewValley/Saves/"
    private static let windows = [defaultRoot.lowercased(), "%winappdataroaming%/stardewvalley/saves/"]
    private static let roots = windows + ["%macappsupport%stardewvalley/saves/", "%macappsupport%/stardewvalley/saves/",
                                          "%linuxxdgconfighome%stardewvalley/saves/", "%linuxxdgconfighome%/stardewvalley/saves/",
                                          "stardewvalley/saves/"]
    let revision: UInt64
    private var files = [String: SteamCloudFile]()
    private var folders = [FarmSlot: Set<String>]()
    private var collisions = Set<UInt64>()
    private var windowsRoots = Set<String>()
    var slots: Set<FarmSlot> { Set(folders.keys) }

    private static func canonical(_ path: String) -> String {
        path.replacingOccurrences(of: "\\", with: "/").precomposedStringWithCanonicalMapping.lowercased()
    }

    init(wire: Data) throws {
        try cloudCheck(!wire.isEmpty && wire.count < 16 << 20, .listing)
        var decoder = ProtobufDecoder(wire)
        var version: UInt64?
        while let field = try decoder.readTag() {
            switch field.fieldNumber {
            case 1:
                try cloudCheck(version == nil && field.wireType == .varint, .listing)
                version = try decoder.readVarint()
            case 3: // is_only_delta
                try cloudCheck(field.wireType == .varint, .listing)
                try cloudCheck(try decoder.readVarint() == 0, .listing)
            default: try decoder.skip(wireType: field.wireType)
            }
        }
        let list = try SteamCloudListing.parse(wire)
        try cloudCheck(version == list.changeNumber, .listing)
        revision = list.changeNumber
        var owner = [UInt64: FarmSlot]()
        for file in list.files {
            let path = file.path.replacingOccurrences(of: "\\", with: "/")
            let key = Self.canonical(path)
            try cloudCheck(!key.isEmpty && key.utf8.count < 2048 && files[key] == nil, .listing)
            files[key] = file
            let parts = path.components(separatedBy: "/")
            guard parts.count >= 2, let slot = FarmSlot(parts[parts.count - 2]) else { continue }
            let root = parts.dropLast(2).joined(separator: "/") + "/"
            if let other = owner[slot.id], other != slot { collisions.insert(slot.id) }
            owner[slot.id] = slot
            guard Self.roots.contains(root.lowercased()) else { collisions.insert(slot.id); continue }
            if Self.windows.contains(root.lowercased()) { windowsRoots.insert(root) }
            folders[slot, default: []].insert(root)
        }
    }

    struct Target: Sendable {
        let paths: [String]
        let entries: [SteamCloudFile]
        let writable: Bool
    }

    struct MissingInfo: Sendable {
        let main: SteamCloudFile
        let path: String
        fileprivate init(main: SteamCloudFile, path: String) {
            self.main = main
            self.path = path
        }
    }

    // target() must have validated the main file, slot, root and spelling. Absence
    // and a tombstone are different: never resurrect a deleted or inactive entry.
    func repairSource(_ slot: FarmSlot) -> MissingInfo? {
        do { _ = try target(slot); return nil }
        catch CloudFailure.cloudInfo {
            guard let root = folders[slot]?.first, Self.windows.contains(root.lowercased()) else { return nil }
            let folder = root + slot.name + "/"
            let info = folder + "SaveGameInfo"
            guard files[Self.canonical(info)] == nil,
                  let main = files[Self.canonical(folder + slot.name)] else { return nil }
            return MissingInfo(main: main, path: info)
        } catch { return nil }
    }

    func verifyRepair(from old: CloudCatalog, farm: CloudFarm) throws {
        guard let missing = old.repairSource(farm.slot) else { throw CloudFailure.changed }
        let after = try target(farm.slot)
        let key = Self.canonical(missing.path)
        try cloudCheck(revision > old.revision && after.writable && after.entries.count == 2 &&
                       after.paths[1] == missing.path &&
                       after.entries[1].sha == steamDigest(farm.body[1]) && after.entries[1].size == farm.body[1].count &&
                       files.filter { $0.key != key } == old.files, .uncertain)
    }

    func issue(for slot: FarmSlot) -> String? {
        do { _ = try target(slot) }
        catch CloudFailure.cloudMain { return "云端缺少可用的主存档" }
        catch CloudFailure.cloudInfo {
            return repairSource(slot) == nil ? "云端缺少可用的 SaveGameInfo" : "缺少 SaveGameInfo · 可修复"
        }
        catch CloudFailure.cloudPair { return "云端两份存档文件均不可用" }
        catch CloudFailure.ambiguous { return "农场编号或目录冲突" }
        catch { return "云端文件信息异常" }
        return nil
    }

    func target(_ slot: FarmSlot) throws -> Target {
        try cloudCheck(!collisions.contains(slot.id) && !slots.contains { $0.id == slot.id && $0 != slot }, .ambiguous)
        guard let folder = folders[slot] else {
            // Create only under the confirmed Windows Auto-Cloud rule. Never resurrect a deleted pair.
            try cloudCheck(windowsRoots.count <= 1, .ambiguous)
            let root = windowsRoots.first ?? Self.defaultRoot
            return Target(paths: slot.names.map { root + slot.name + "/" + $0 }, entries: [], writable: true)
        }
        guard folder.count == 1, let root = folder.first else { throw CloudFailure.ambiguous }
        // Steam may still list deleted or unavailable entries. Keep them in the
        // snapshot, never treat a partial pair as permission to create a new farm.
        let pair = try slot.names.map { leaf -> SteamCloudFile? in
            let path = root + slot.name + "/" + leaf
            guard let file = files[Self.canonical(path)], file.persistState == 0 else { return nil }
            try cloudCheck(file.path.replacingOccurrences(of: "\\", with: "/") == path, .ambiguous)
            try cloudCheck(file.sha.count == 20 && file.size > 0 && file.size <= CloudFarm.limit, .unsafe)
            return file
        }
        guard let main = pair[0] else { throw pair[1] == nil ? CloudFailure.cloudPair : .cloudMain }
        guard let info = pair[1] else { throw CloudFailure.cloudInfo }
        let entries = [main, info]
        return Target(paths: entries.map(\.path), entries: entries, writable: Self.windows.contains(root.lowercased()))
    }

    func verifyUpdate(from old: CloudCatalog, sent: CloudFarm) throws {
        let before = try old.target(sent.slot)
        let after = try target(sent.slot)
        let selected = Set(before.paths.map(Self.canonical))
        try cloudCheck(revision > old.revision && after.paths.map(Self.canonical) == before.paths.map(Self.canonical) &&
            after.entries.count == 2 && zip(after.entries, sent.body).allSatisfy { $0.size == $1.count && $0.sha == steamDigest($1) } &&
            files.filter { !selected.contains($0.key) } == old.files.filter { !selected.contains($0.key) }, .uncertain)
    }
}
