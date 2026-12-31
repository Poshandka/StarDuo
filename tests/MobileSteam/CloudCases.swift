import Foundation

// No credentials or external inputs. Exercise the actual Steam listing decoder, disk store,
// decision engine and two-way transfers with a second, independently mutable endpoint.
private let farm = FarmSlot("小梨_测试_12345")!
private let other = FarmSlot("River_999")!
private func pair(_ day: Int, _ gold: Int = 500, slot: FarmSlot = farm, id: Int = 456) throws -> CloudFarm {
    let who = "<name>梨</name><UniqueMultiplayerID>\(id)</UniqueMultiplayerID><money>\(gold)</money><farmName>溪流</farmName>"
    let version = "<gameVersion>1.6.15</gameVersion>"
    let main = "<SaveGame><player>\(who)</player><uniqueIDForThisGame>\(slot.id)</uniqueIDForThisGame><currentSeason>fall</currentSeason><year>2</year><dayOfMonth>\(day)</dayOfMonth>\(version)</SaveGame>"
    let info = "<Farmer>\(who)<yearForSaveGame>2</yearForSaveGame><seasonForSaveGame>2</seasonForSaveGame><dayOfMonthForSaveGame>\(day)</dayOfMonthForSaveGame>\(version)</Farmer>"
    return try CloudFarm(slot, [Data(main.utf8), Data(info.utf8)])
}

private func paths(_ slot: FarmSlot) -> [String] {
    slot.names.map { CloudCatalog.defaultRoot + slot.name + "/" + $0 }
}

private func wire(_ files: [String: Data], revision: UInt64 = 1, delta: Bool = false,
                  deleted: String? = nil, badPrefix: Bool = false) -> Data {
    var list = ProtobufEncoder()
    list.writeUInt64(fieldNumber: 1, value: revision)
    list.writeBool(fieldNumber: 3, value: delta)
    for (name, data) in files {
        var file = ProtobufEncoder()
        file.writeString(fieldNumber: 1, value: name)
        file.writeBytes(fieldNumber: 2, value: steamDigest(data))
        file.writeUInt64(fieldNumber: 4, value: UInt64(data.count))
        if name == deleted { file.writeUInt32(fieldNumber: 5, value: 1) }
        if badPrefix { file.writeUInt32(fieldNumber: 7, value: 12) }
        list.writeBytes(fieldNumber: 2, value: file.data)
    }
    return list.data
}

@MainActor private final class Server: FarmCloud {
    var account: UInt64 = 7
    var revision: UInt64 = 1
    var files = [String: Data]()
    var uploads = 0
    var downloads = 0
    var offline = false
    var corrupt = false
    var loseAck = false
    var partial = false
    var outside = false
    var onDownload: (() -> Void)?
    var onUpload: (() throws -> Void)?

    func put(_ pair: CloudFarm) {
        for (path, body) in zip(paths(pair.slot), pair.body) { files[path] = body }
        revision += 1
    }
    func catalog() async throws -> CloudCatalog {
        if offline { throw URLError(.notConnectedToInternet) }
        return try CloudCatalog(wire: wire(files, revision: revision))
    }
    func download(_ file: SteamCloudFile) async throws -> Data {
        downloads += 1
        let data = files[file.path]!
        onDownload?()
        onDownload = nil
        return corrupt ? data + Data([0]) : data
    }
    func uploadInfo(_ data: Data, to target: CloudCatalog.MissingInfo,
                    valid: (CloudUploadPhase) async throws -> Void) async throws {
        uploads += 1
        try await valid(.file)
        try onUpload?()
        onUpload = nil
        try await valid(.commit)
        precondition(files[target.path] == nil)
        files[target.path] = data
        revision += 1
        if outside { files["other"] = Data("changed".utf8) }
        if loseAck { throw URLError(.timedOut) }
    }
    func upload(_ data: CloudFarm, paths names: [String], valid: (CloudUploadPhase) async throws -> Void) async throws {
        precondition(names == paths(data.slot))
        uploads += 1
        for _ in names { try await valid(.file) }
        try onUpload?()
        onUpload = nil
        try await valid(.commit)
        if partial {
            files[names[0]] = data.body[0]
            revision += 1
            throw URLError(.networkConnectionLost)
        }
        put(data)
        if outside { files["other"] = Data("changed".utf8) }
        if loseAck { throw URLError(.timedOut) }
    }
}

// No real FarmCloud can be injected here. The only peer is a new in-memory server,
// and each side gets a new disposable directory outside the active save tree.
@MainActor func verifyRebuiltPair(_ pair: CloudFarm) async throws {
    let files = FileManager.default
    let root = files.temporaryDirectory.appendingPathComponent("info-check-" + UUID().uuidString)
    try files.createDirectory(at: root, withIntermediateDirectories: false)
    defer { try? files.removeItem(at: root) }
    let server = Server()
    func fresh(_ leaf: String) throws -> CloudStore {
        let dir = root.appendingPathComponent(leaf)
        try files.createDirectory(at: dir, withIntermediateDirectories: false)
        return CloudStore(documents: dir, support: dir)
    }
    let left = try fresh("source"), right = try fresh("destination")
    let a = FarmSync(store: left, server: server), b = FarmSync(store: right, server: server)
    try left.install(pair, replacing: nil)
    try await a.apply(.send, to: a.compare(pair.slot))
    try await b.apply(.receive, to: b.compare(pair.slot))
    try cloudCheck(try right.local(pair.slot)?.body == pair.body, .integrity)
    try cloudCheck(try await b.compare(pair.slot).plan == .same, .changed)
    try cloudCheck(try await a.compare(pair.slot).plan == .same, .changed)
    try cloudCheck(server.uploads == 1 && server.files.count == 2, .integrity)
}

@main @MainActor struct CloudCases {
    private static var count = 0
    private static func check(_ ok: Bool, line: UInt = #line) {
        precondition(ok, "Cloud check failed at \(line)")
        count += 1
    }
    private static func reject(_ expected: CloudFailure? = nil, line: UInt = #line,
                               _ action: () async throws -> Void) async {
        do { try await action(); fatalError("Unexpected success at \(line)") }
        catch { check(expected == nil || error as? CloudFailure == expected, line: line) }
    }

    private static func repairCases(_ a: CloudFarm, _ b: CloudFarm, in root: URL) async throws {
        let names = paths(farm)
        let initial = [names[0]: a.body[0], "other": Data("unrelated".utf8)]
        let server = Server()
        server.files = initial
        let store = CloudStore(documents: root, support: root)
        let sync = FarmSync(store: store, server: server)
        func preview() async throws -> CloudRepair {
            try await sync.previewRepair(farm, from: server.catalog())
        }
        let first = try await preview()
        check(first.downloadsCopy && first.farm.body[0] == a.body[0] && first.farm.progress == a.progress)
        check(try store.slots().isEmpty && server.uploads == 0 && server.files == initial)
        let removed = try CloudCatalog(wire: wire([:], revision: 2))
        await reject(.uncertain) { try removed.verifyRepair(from: await server.catalog(), farm: first.farm) }
        let second = try await preview()
        await reject(.changed) { _ = try await sync.confirmRepair(first) }
        server.account += 1
        await reject(.account) { _ = try await sync.confirmRepair(second) }
        server.account -= 1
        let stale = try await preview()
        server.revision += 1
        await reject(.changed) { _ = try await sync.confirmRepair(stale) }
        server.corrupt = true
        await reject(.integrity) { _ = try await preview() }
        server.corrupt = false
        let interrupted = try await preview()
        check(server.uploads == 0)
        server.onUpload = { server.revision += 1 }
        await reject(.repairUnverified) { _ = try await sync.confirmRepair(interrupted) }
        check(server.files == initial)
        for failure in 0..<3 {
            let item = try await preview()
            server.loseAck = failure == 0
            server.outside = failure == 1
            server.corrupt = failure == 2
            await reject(.repairUnverified) { _ = try await sync.confirmRepair(item) }
            await reject(.changed) { _ = try await sync.confirmRepair(item) }
            check(try store.slots().isEmpty && server.files[names[0]] == a.body[0] && server.uploads == failure + 2)
            server.files = initial
            server.loseAck = false
            server.outside = false
            server.corrupt = false
        }
        let item = try await preview()
        let before = server.downloads
        let result = try await sync.confirmRepair(item)
        check(result.issue(for: farm) == nil && server.downloads == before + 2)
        check(try store.local(farm)?.body == item.farm.body)
        check(try await sync.compare(farm).plan == .same)
        await reject(.changed) { _ = try await sync.confirmRepair(item) }
        check(server.uploads == 5 && server.files == initial.merging([names[1]: item.farm.body[1]]) { _, new in new })

        server.files = initial
        let withLocal = try await preview()
        check(!withLocal.downloadsCopy)
        try store.install(b, replacing: item.farm.digest)
        await reject(.changed) { _ = try await sync.confirmRepair(withLocal) }
        _ = try await sync.confirmRepair(preview())
        check(try store.local(farm)?.body == b.body && server.files[names[0]] == a.body[0] && server.uploads == 6)
    }

    static func main() async throws {
        let manager = FileManager.default
        let root = manager.temporaryDirectory.appendingPathComponent("sd-cloud-" + UUID().uuidString)
        try manager.createDirectory(at: root, withIntermediateDirectories: false)
        defer { try? manager.removeItem(at: root) }
        let store = CloudStore(documents: root, support: root)
        let server = Server()
        let sync = FarmSync(store: store, server: server)
        let slot = root.appendingPathComponent("Saves/" + farm.name)
        let a = try pair(1), b = try pair(2), c = try pair(3)
        let repairs = root.appendingPathComponent("repairs")
        try manager.createDirectory(at: repairs, withIntermediateDirectories: false)
        try await repairCases(a, b, in: repairs)
        let raw = String(decoding: c.body[0], as: UTF8.self)
        let sample = raw.replacingOccurrences(of: "<SaveGame>", with: "<SaveGame xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">")
            .replacingOccurrences(of: "<player>", with: "<player><dayOfMonthForSaveGame>1</dayOfMonthForSaveGame><items><Item xsi:nil=\"true\"/></items>")
            .replacingOccurrences(of: "梨</name>", with: "梨 &amp; 橘</name>")
            .replacingOccurrences(of: "</SaveGame>", with: "<farmhands><player><name>other</name></player></farmhands></SaveGame>")
        let restored = try RebuildInfo.pair(Data(sample.utf8), slot: farm, timestamp: 1_700_000_000)
        check(restored.progress == c.progress && restored.body[0] == Data(sample.utf8))
        let summary = String(decoding: restored.body[1], as: UTF8.self)
        check(!summary.contains("other") && summary.contains("梨 &amp; 橘"))
        check(summary.contains("xsi:nil=\"true\"") && summary.contains("xmlns:xsi="))
        try await verifyRebuiltPair(restored)
        for broken in [raw + "<", raw.replacingOccurrences(of: "<player>", with: "<player/><player>"),
                       raw.replacingOccurrences(of: "12345", with: "99"),
                       raw.replacingOccurrences(of: "<dayOfMonth>3", with: "<dayOfMonth>29"),
                       raw.replacingOccurrences(of: "1.6.15", with: "9.0.0"),
                       "<!DOCTYPE SaveGame>" + raw] {
            await reject { _ = try RebuildInfo.pair(Data(broken.utf8), slot: farm, timestamp: 0) }
        }
        let progress = try pair(28, 12345).progress
        check(progress.dateLabel == "第2年 · 秋28日")
        check(progress.summary == "第 2 年 · 秋 28 日 · 12345 金")
        let names = paths(farm)
        for bad in [".bad_1", "../River_1", "A\\B_1", "A_1/../B_2", "A_+1", "A_0", "A_1_", "a\u{202E}_1"] {
            check(FarmSlot(bad) == nil)
        }
        await reject(.invalid) { _ = try CloudFarm(other, a.body) }
        await reject(.invalid) { _ = try CloudFarm(farm, [a.body[0], b.body[1]]) }
        await reject(.invalid) { _ = try CloudFarm(farm, [a.body[0], pair(1, id: 789).body[1]]) }
        for invalid in ["<!DOCTYPE SaveGame>", "<broken>"] {
            await reject(.invalid) { _ = try CloudFarm(farm, [Data(invalid.utf8) + a.body[0], a.body[1]]) }
        }
        let newer = String(decoding: a.body[0], as: UTF8.self).replacingOccurrences(of: "1.6.15", with: "1.6.16")
        await reject(.invalid) { _ = try CloudFarm(farm, [Data(newer.utf8), a.body[1]]) }
        await reject(.listing) { _ = try CloudCatalog(wire: Data()) }
        await reject(.listing) { _ = try CloudCatalog(wire: wire([:], delta: true)) }
        await reject { _ = try CloudCatalog(wire: wire(["a": Data()], badPrefix: true)) }
        await reject(.listing) { _ = try CloudCatalog(wire: wire(["A": Data(), "a": Data()])) }
        let infoOnly = try CloudCatalog(wire: wire([names[1]: a.body[1]]))
        let oldOnly = try CloudCatalog(wire: wire([names[0] + "_old": a.body[0]]))
        let mainOnly = try CloudCatalog(wire: wire([names[0]: a.body[0]]))
        let duplicate = try CloudCatalog(wire: wire([names[0]: a.body[0], CloudCatalog.defaultRoot + "River_12345/SaveGameInfo": a.body[1]]))
        check(infoOnly.issue(for: farm) == "云端缺少可用的主存档")
        check(mainOnly.issue(for: farm) == "缺少 SaveGameInfo · 可修复")
        check(mainOnly.repairSource(farm)?.path == names[1])
        let deleted = try CloudCatalog(wire: wire([names[0]: a.body[0], names[1]: a.body[1]], deleted: names[1]))
        let mac = names[0].replacingOccurrences(of: "%WinAppDataRoaming%", with: "%MacAppSupport%")
        let readOnly = try CloudCatalog(wire: wire([mac: a.body[0]]))
        for unsafe in [infoOnly, oldOnly, deleted, readOnly, duplicate] {
            check(unsafe.repairSource(farm) == nil)
        }
        check(oldOnly.issue(for: farm) == "云端两份存档文件均不可用")
        check(duplicate.issue(for: farm) == "农场编号或目录冲突")
        await reject(.cloudMain) { _ = try infoOnly.target(farm) }
        await reject(.cloudPair) { _ = try oldOnly.target(farm) }
        await reject(.cloudInfo) {
            _ = try CloudCatalog(wire: wire([names[0]: a.body[0], names[1]: a.body[1]], deleted: names[1])).target(farm)
        }
        await reject(.ambiguous) {
            _ = try CloudCatalog(wire: wire(["wrong/River_12345/River_12345": a.body[0]])).target(farm)
        }
        for bad in ["http://x.steamcontent.com", "https://steamcontent.com.bad.test", "https://user@x.steamcontent.com",
                    "https://x.steamcontent.com:8000", "https://unrelated.storage.googleapis.com"] {
            await reject(.transport) { _ = try CloudHTTP.request(URL(string: bad), []) }
        }
        let good = URL(string: "https://test.steamcontent.com/file")
        await reject(.transport) { _ = try CloudHTTP.request(good, [("Host", "elsewhere")]) }
        await reject(.transport) { _ = try CloudHTTP.request(good, [("x", "a\r\nb")]) }
        var chunk = SteamCloudUploadBlock()
        chunk.host = "test.steamcontent.com"
        chunk.length = 4
        try CloudHTTP.validate([chunk], count: 4)
        await reject(.transport) { try CloudHTTP.validate([chunk, chunk], count: 8) }
        await reject(.transport) { try CloudHTTP.validate([chunk], count: 3) }

        // Upgrading from 337 can leave a local Mod, a config and a snapshot next to Saves.
        // A download and a subsequent overnight upload must leave all three alone.
        let localOnly = ["Mods/Example/manifest.json", "Mods/Example/config.json", "Mod同步备份/StarDuo-test.sdsync"]
        for name in localOnly {
            let url = root.appendingPathComponent(name)
            try manager.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try Data(name.utf8).write(to: url)
        }

        // Only one complete farm is eligible. A partial second farm and history must be left alone.
        server.put(a)
        server.files[paths(other)[0]] = try pair(4, slot: other).body[0]
        server.files[names[0] + "_old"] = Data("old".utf8)
        let sentinel = server.files
        await reject(.cloudInfo) { _ = try await sync.compare(other) }
        server.corrupt = true
        await reject(.integrity) { _ = try await sync.compare(farm) }
        server.corrupt = false
        let first = try await sync.compare(farm)
        check(first.plan == .receive)
        check(try store.local(farm) == nil)
        try await sync.apply(.receive, to: first)
        check(try store.local(farm)?.digest == a.digest)
        check(try await sync.compare(farm).plan == .same && server.uploads == 0)
        let extra = slot.appendingPathComponent("mod-data.json")
        let old = slot.appendingPathComponent("SaveGameInfo_old")
        for path in [extra, old] { try Data("keep".utf8).write(to: path) }
        let checkpoint = root.appendingPathComponent("Checkpoints")
        try manager.createDirectory(at: checkpoint, withIntermediateDirectories: false)
        try a.body[0].write(to: checkpoint.appendingPathComponent("untouched"))

        server.put(b)
        let update = try await sync.compare(farm)
        check(update.plan == .receive)
        server.put(c)
        await reject(.changed) { try await sync.apply(.receive, to: update) }
        check(try store.local(farm)?.digest == a.digest)
        try await sync.apply(.receive, to: sync.compare(farm))
        check(try store.local(farm)?.digest == c.digest)
        for path in [extra, old] { check(try Data(contentsOf: path) == Data("keep".utf8)) }
        let backup = root.appendingPathComponent("Steam云存档备份")
        let saved = try manager.contentsOfDirectory(at: backup, includingPropertiesForKeys: nil)
        check(try saved.contains { try Data(contentsOf: $0.appendingPathComponent(farm.name + "/" + farm.name)) == a.body[0] })
        try store.install(pair(4), replacing: c.digest)
        server.offline = true
        await reject { _ = try await sync.overnight(farm, player: 456, date: pair(4).progress.date) }
        check(server.uploads == 0)
        server.offline = false
        let retry = FarmSync(store: store, server: server)
        check(try await retry.compare(farm).plan == .send)
        await reject(.conflict) { _ = try await retry.overnight(farm, player: 456, date: c.progress.date) }
        await reject(.conflict) { _ = try await retry.overnight(farm, player: 123, date: pair(4).progress.date) }
        let readCount = server.downloads
        _ = try await retry.overnight(farm, player: 456, date: pair(4).progress.date)
        check(server.uploads == 1 && server.downloads >= readCount + 4)
        check(try server.files[names[0]] == pair(4).body[0])
        check(server.files[names[0] + "_old"] == sentinel[names[0] + "_old"])
        check(server.files[paths(other)[0]] == sentinel[paths(other)[0]])
        check(Set(server.files.keys) == Set(sentinel.keys))
        for name in localOnly {
            check(try Data(contentsOf: root.appendingPathComponent(name)) == Data(name.utf8))
        }
        check(try Data(contentsOf: checkpoint.appendingPathComponent("untouched")) == a.body[0])

        try store.install(pair(5, 555), replacing: pair(4).digest)
        server.put(try pair(5, 567))
        let conflict = try await sync.compare(farm)
        check(conflict.plan == .conflict)
        await reject(.conflict) { _ = try await sync.overnight(farm, player: 456, date: pair(5).progress.date) }
        check(try store.local(farm)?.progress.gold == 555 && server.uploads == 1)
        check(try server.files[names[1]] == pair(5, 567).body[1])
        server.account = 8
        await reject(.account) { try await sync.apply(.send, to: conflict) }
        check(try store.record(farm, 8).base == nil)
        server.account = 7
        try store.install(pair(6), replacing: pair(5, 555).digest)
        await reject(.changed) { try await sync.apply(.receive, to: conflict) }
        try await sync.apply(.receive, to: sync.compare(farm))
        check(try store.local(farm)?.progress.gold == 567)
        try store.install(pair(6), replacing: pair(5, 567).digest)
        server.put(try pair(6, 512))
        try await sync.apply(.send, to: sync.compare(farm))
        check(try server.files[names[0]] == pair(6).body[0])

        try store.install(pair(7), replacing: pair(6).digest)
        server.loseAck = true
        await reject(.uncertain) { try await sync.apply(.send, to: sync.compare(farm)) }
        check(try store.record(farm, 7).attempted == pair(7).digest)
        server.loseAck = false
        let attempts = server.uploads
        check(try await retry.compare(farm).plan == .same)
        check(try store.record(farm, 7).attempted == nil && attempts == server.uploads)
        try store.install(pair(8), replacing: pair(7).digest)
        server.onDownload = { server.revision += 1 }
        await reject(.changed) { _ = try await sync.compare(farm) }
        server.onUpload = { try store.install(pair(9), replacing: pair(8).digest) }
        await reject(.uncertain) { try await sync.apply(.send, to: sync.compare(farm)) }
        check(try await retry.compare(farm).plan == .conflict)
        server.outside = true
        await reject(.uncertain) { try await sync.apply(.send, to: sync.compare(farm)) }
        server.outside = false
        check(try await sync.compare(farm).plan == .same)
        try store.install(pair(10), replacing: pair(9).digest)
        server.partial = true
        await reject(.uncertain) { try await sync.apply(.send, to: sync.compare(farm)) }
        await reject(.invalid) { _ = try await retry.compare(farm) }
        check(try store.local(farm)?.digest == pair(10).digest)

        let empty = Server()
        let fresh = FarmSync(store: store, server: empty)
        empty.account = 10
        let create = try await fresh.compare(farm)
        check(create.plan == .send)
        try await fresh.apply(.send, to: create)
        check(Set(empty.files.keys) == Set(names))
        // Same day and gold can conceal a different map, item or event.
        let standard = try pair(10)
        let changed = String(decoding: standard.body[0], as: UTF8.self)
            .replacingOccurrences(of: "</SaveGame>", with: "<event>1</event></SaveGame>")
        let different = try CloudFarm(farm, [Data(changed.utf8), standard.body[1]])
        empty.account = 11
        empty.put(different)
        let equalFields = try await fresh.compare(farm)
        check(equalFields.plan == .conflict && equalFields.local?.progress == equalFields.cloud?.progress)
        check(equalFields.local?.digest != equalFields.cloud?.digest)
        check(try store.record(farm, 11).base == nil)
        await reject(.conflict) { _ = try await fresh.overnight(farm, player: 456, date: standard.progress.date) }
        check(empty.uploads == 1)

        // A stale confirmation must not erase newer sync history, even when
        // neither endpoint has changed its pair of files.
        let shared = Server()
        shared.account = 12
        shared.put(try pair(9))
        let second = FarmSync(store: store, server: shared)
        let prior = try await second.compare(farm)
        let newerRecord = CloudRecord(base: different.digest)
        shared.onUpload = { try store.setRecord(newerRecord, farm, shared.account) }
        await reject(.uncertain) { try await second.apply(.send, to: prior) }
        check(try store.record(farm, shared.account) == newerRecord)
        check(try shared.files[names[0]] == pair(9).body[0])
        check(try store.local(farm)?.digest == standard.digest)
        await reject(.changed) { try await second.apply(.receive, to: prior) }

        // A same-revision rewrite on the other device must change the manifest.
        let beforeRewrite = try await second.compare(farm)
        shared.onUpload = {
            for (name, bytes) in zip(names, different.body) { shared.files[name] = bytes }
        }
        await reject(.uncertain) { try await second.apply(.send, to: beforeRewrite) }
        check(names.compactMap { shared.files[$0] } == different.body)
        check(try await second.compare(farm).plan == .conflict)
        check(try store.local(farm)?.digest == standard.digest)
        try manager.removeItem(at: slot.appendingPathComponent("SaveGameInfo"))
        await reject(.partial) { _ = try await fresh.compare(farm) }
        try manager.createSymbolicLink(at: slot.appendingPathComponent("SaveGameInfo"), withDestinationURL: old)
        await reject(.unsafe) { _ = try await fresh.compare(farm) }
        print("PASS: \(count) Steam Cloud checks, synthetic farms and in-memory transport")
    }
}
