import Darwin
import Foundation

// The comparison base belongs to one account and farm. Never persist a Steam token, ID or signed URL.
struct CloudRecord: Codable, Equatable, Sendable {
    var base: String?
    var attempted: String?
}

struct CloudStore: Sendable {
    let documents: URL
    let support: URL
    private var files: FileManager { .default }
    private var saves: URL { documents.appendingPathComponent("Saves", isDirectory: true) }
    private var backups: URL { documents.appendingPathComponent("Steam云存档备份", isDirectory: true) }

    private func directory(_ url: URL, create: Bool = false) throws -> Bool {
        var st = stat()
        if lstat(url.path, &st) != 0 {
            try cloudCheck(errno == ENOENT, .unsafe)
            guard create else { return false }
            try files.createDirectory(at: url, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
            try cloudCheck(lstat(url.path, &st) == 0, .write)
        }
        try cloudCheck(st.st_mode & S_IFMT == S_IFDIR, .unsafe)
        return true
    }

    private func bytes(_ url: URL, limit: Int = CloudFarm.limit) throws -> Data? {
        let fd = open(url.path, O_RDONLY | O_NOFOLLOW | O_NONBLOCK)
        if fd < 0 && errno == ENOENT { return nil }
        try cloudCheck(fd >= 0, .unsafe)
        let handle = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
        defer { try? handle.close() }
        var st = stat()
        try cloudCheck(fstat(fd, &st) == 0 && st.st_mode & S_IFMT == S_IFREG && st.st_nlink == 1 &&
                       st.st_size > 0 && st.st_size <= limit, .unsafe)
        guard let data = try handle.read(upToCount: Int(st.st_size) + 1), data.count == st.st_size else { throw CloudFailure.changed }
        return data
    }

    func slots() throws -> Set<FarmSlot> {
        guard try directory(saves) else { return [] }
        return Set(try files.contentsOfDirectory(atPath: saves.path).compactMap(FarmSlot.init))
    }

    private func localFiles(_ slot: FarmSlot) throws -> [Data]? {
        let names = try slots().filter { $0.id == slot.id }
        guard !names.isEmpty else { return nil }
        try cloudCheck(names == [slot], .ambiguous)
        return try pair(slot, in: saves.appendingPathComponent(slot.name))
    }

    func local(_ slot: FarmSlot) throws -> CloudFarm? {
        try localFiles(slot).map { try CloudFarm(slot, $0) }
    }

    // Compare bytes of an already validated pair without parsing the full world on every block.
    func localDigest(_ slot: FarmSlot) throws -> String? {
        try localFiles(slot)?.map(cloudHash).joined()
    }

    private func read(_ slot: FarmSlot, in folder: URL) throws -> CloudFarm {
        try CloudFarm(slot, pair(slot, in: folder))
    }

    private func pair(_ slot: FarmSlot, in folder: URL) throws -> [Data] {
        try cloudCheck(try directory(folder), .changed)
        return try slot.names.map { leaf in
            guard let data = try bytes(folder.appendingPathComponent(leaf)) else { throw CloudFailure.partial }
            return data
        }
    }

    private func stateURL(_ slot: FarmSlot, _ account: UInt64) throws -> URL {
        try cloudCheck(account != 0, .account)
        let root = support.appendingPathComponent("SteamCloud", isDirectory: true)
        _ = try directory(root, create: true)
        let key = cloudHash(Data("413150/\(account)/\(slot.name.precomposedStringWithCanonicalMapping)".utf8))
        return root.appendingPathComponent(key + ".json")
    }

    func record(_ slot: FarmSlot, _ account: UInt64) throws -> CloudRecord {
        guard let data = try bytes(stateURL(slot, account), limit: 2048) else { return CloudRecord() }
        return try JSONDecoder().decode(CloudRecord.self, from: data)
    }

    func setRecord(_ record: CloudRecord, _ slot: FarmSlot, _ account: UInt64) throws {
        try JSONEncoder().encode(record).write(to: stateURL(slot, account), options: .atomic)
    }

    // Backups are accessible from Files. Reopening the same conflict does not duplicate large saves.
    func archive(_ farm: CloudFarm) throws {
        _ = try directory(backups, create: true)
        let key = farm.progress.summary + "-" + cloudHash(Data(farm.digest.utf8)).prefix(20)
        let parent = backups.appendingPathComponent("进度-" + key)
        _ = try directory(parent, create: true)
        let folder = parent.appendingPathComponent(farm.slot.name)
        if try directory(folder) {
            try cloudCheck(try read(farm.slot, in: folder).digest == farm.digest, .write)
            return
        }
        let temp = parent.appendingPathComponent(".pending-" + UUID().uuidString)
        try files.createDirectory(at: temp, withIntermediateDirectories: false)
        defer { try? files.removeItem(at: temp) }
        try stage(farm, in: temp)
        try cloudCheck(renamex_np(temp.path, folder.path, UInt32(RENAME_EXCL)) == 0, .write)
    }

    private func stage(_ farm: CloudFarm, in folder: URL) throws {
        for (leaf, data) in zip(farm.slot.names, farm.body) {
            try data.write(to: folder.appendingPathComponent(leaf), options: .withoutOverwriting)
        }
        try cloudCheck(try read(farm.slot, in: folder).digest == farm.digest, .write)
    }

    // The home screen is the only caller allowed to replace local progress. Keep the outgoing
    // folder whole. Retain local companion files (including _old and Mod data) in the active slot.
    func install(_ farm: CloudFarm, replacing expected: String?) throws {
        _ = try directory(saves, create: true)
        _ = try directory(backups, create: true)
        let slot = farm.slot
        let target = saves.appendingPathComponent(slot.name)
        let parent = backups.appendingPathComponent("替换前-" + UUID().uuidString)
        try files.createDirectory(at: parent, withIntermediateDirectories: false)
        let staging = parent.appendingPathComponent(slot.name)
        var published = false
        defer { if !published || expected == nil { try? files.removeItem(at: parent) } }
        try files.createDirectory(at: staging, withIntermediateDirectories: false)
        if expected != nil {
            try cloudCheck(try directory(target), .changed)
            for name in try files.contentsOfDirectory(atPath: target.path) where !slot.names.contains(name) {
                let item = target.appendingPathComponent(name)
                try cloudCheck(try item.resourceValues(forKeys: [.isSymbolicLinkKey]).isSymbolicLink != true, .unsafe)
                try files.copyItem(at: item, to: staging.appendingPathComponent(name))
            }
        }
        try stage(farm, in: staging)
        try cloudCheck(try localDigest(slot) == expected, .changed)
        try cloudCheck(renamex_np(staging.path, target.path, UInt32(expected == nil ? RENAME_EXCL : RENAME_SWAP)) == 0, .write)
        published = true
        try cloudCheck(try localDigest(slot) == farm.digest, .write)
    }
}
