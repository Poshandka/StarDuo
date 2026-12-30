import Foundation

// No socket or Steam credentials. Compile the actual CloudService against a scripted CM and
// a transport that records bytes in memory. Fail if deletion or a third file is requested.
typealias LabAuth = (refreshToken: String, accessToken: String, accountName: String)
@MainActor enum SteamSignIn {
    static var transient: (String, String)?
}

@MainActor final class SteamSession {
    static var active: SteamSession!
    var connectionState = SteamConnectionState.disconnected
    var steamID: UInt64 = 123
    let cellID: UInt32 = 2
    var data = [String: Data]()
    var revision: UInt64 = 1
    var calls = [SteamServiceMethod]()
    var aborts = 0
    var path = ""
    var batch = [String: Data]()
    var pending = [String]()
    var duplicate = false
    var encrypted = false
    var deny = false
    var afterStaging: (() -> Void)?
    init() { Self.active = self }
    func connectAndLogin() async throws { connectionState = .authenticated }
    func ensureConnected() async throws {}
    func suspend() async { connectionState = .disconnected }
    func logoff() { steamID = 0 }

    func callServiceMethodWithResult(method: SteamServiceMethod, body: Data, timeout: Double) async throws -> (eresult: Int32, body: Data) {
        var request = ProtobufDecoder(body)
        var fields = [UInt32: UInt64]()
        var bytes = [UInt32: [Data]]()
        while let tag = try request.readTag() {
            if tag.wireType == .varint { fields[tag.fieldNumber] = try request.readVarint() }
            else { bytes[tag.fieldNumber, default: []].append(try request.readBytes()) }
        }
        calls.append(method)
        if deny { return (15, Data()) }
        var result = ProtobufEncoder()
        let id = method == .cloudClientCommitFileUpload ? fields[2] : fields[1]
        precondition(id == 413150)
        switch method {
        case .cloudGetAppFileChangelist:
            result.writeUInt64(fieldNumber: 1, value: revision)
            for (file, payload) in data {
                var item = ProtobufEncoder()
                item.writeString(fieldNumber: 1, value: file)
                item.writeBytes(fieldNumber: 2, value: steamDigest(payload))
                item.writeUInt64(fieldNumber: 4, value: UInt64(payload.count))
                result.writeBytes(fieldNumber: 2, value: item.data)
            }
        case .cloudClientFileDownload:
            path = String(decoding: bytes[2]![0], as: UTF8.self)
            result.writeUInt64(fieldNumber: 3, value: UInt64(data[path]!.count))
        case .cloudBeginAppUploadBatch:
            pending = bytes[3]!.map { String(decoding: $0, as: UTF8.self) }
            precondition(pending.count == 2 && bytes[4] == nil && fields[6] == 16826371)
            result.writeUInt64(fieldNumber: 1, value: 101)
        case .cloudClientBeginFileUpload:
            path = String(decoding: bytes[6]![0], as: UTF8.self)
            precondition(fields[13] == 101 && pending.removeFirst() == path)
            if duplicate { return (29, Data()) }
            result.writeBool(fieldNumber: 1, value: encrypted)
            var block = ProtobufEncoder()
            block.writeUInt64(fieldNumber: 7, value: fields[2]!)
            result.writeBytes(fieldNumber: 2, value: block.data)
        case .cloudClientCommitFileUpload:
            precondition(bytes[4] == [Data(path.utf8)] && fields[1] == 1)
            precondition(bytes[3] == [steamDigest(batch[path]!)])
            if pending.isEmpty {
                afterStaging?()
                afterStaging = nil
            }
            result.writeUInt32(fieldNumber: 1, value: 1)
        case .cloudCompleteAppUploadBatch:
            precondition(fields[2] == 101)
            if fields[3] == 1 {
                precondition(pending.isEmpty)
                data.merge(batch) { _, new in new }
                revision += 1
            } else { aborts += 1 }
            batch.removeAll()
        default: fatalError("unexpected Steam request")
        }
        return (1, result.data)
    }
}

@MainActor enum CloudHTTP {
    static func download(_ info: SteamCloudDownloadInfo, _ entry: SteamCloudFile) async throws -> Data {
        let session = SteamSession.active!
        precondition(info.rawSize == entry.size && session.path == entry.path)
        return session.data[entry.path]!
    }
    static func upload(_ data: Data, blocks: [SteamCloudUploadBlock]) async throws {
        let session = SteamSession.active!
        precondition(blocks.count == 1 && blocks[0].length == data.count)
        session.batch[session.path] = data
    }
}

@MainActor struct SteamLibraryFetcher {
    struct Rule {
        let path: String
        let root = "WinAppDataRoaming", pattern = "*"
        let recursive = true
    }
    struct Game {
        let appID = EntitlementGate.app, branchBuildID = EntitlementGate.build
        let branch = "public", installDir = "Stardew Valley"
        let supportsWindows = true
        let saveFiles: [Rule]
    }
    static var owned = true
    static var rule = "StardewValley/Saves"
    let session: SteamSession
    func ownedAppIDs() async throws -> Set<UInt32> { Self.owned ? [413150] : [] }
    func fetchInstallInfo(appID: UInt32) async throws -> Game? { Game(saveFiles: [Rule(path: Self.rule)]) }
}

@main @MainActor struct ServiceCases {
    static func reject(_ reason: CloudFailure, _ action: () async throws -> Void) async {
        do { try await action(); fatalError("missing refusal") }
        catch { precondition(error as? CloudFailure == reason) }
    }
    static func main() async throws {
        let temp = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: temp, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: temp) }
        let service = CloudService()
        let session = SteamSession.active!
        let auth: LabAuth = ("fixture", "", "fixture")
        SteamLibraryFetcher.owned = false
        await reject(.ownership) { try await service.login(auth) }
        SteamLibraryFetcher.owned = true
        SteamLibraryFetcher.rule = "StardewValley/Saves-Wrong"
        await reject(.rules) { try await service.login(auth) }
        SteamLibraryFetcher.rule = "StardewValley\\Saves\\"
        try await service.login(auth)
        precondition(SteamSignIn.transient == nil)
        let store = CloudStore(documents: temp, support: temp)
        let sync = FarmSync(store: store, server: service)
        let slot = FarmSlot("Probe_1337")!
        let host = "<gameVersion>1.6.15</gameVersion><name>Probe</name><farmName>Farm</farmName><money>900</money><UniqueMultiplayerID>23</UniqueMultiplayerID>"
        let main = "<SaveGame><gameVersion>1.6.15</gameVersion><player>\(host)</player><uniqueIDForThisGame>1337</uniqueIDForThisGame><currentSeason>summer</currentSeason><year>3</year><dayOfMonth>8</dayOfMonth></SaveGame>"
        let info = "<Farmer>\(host)<yearForSaveGame>3</yearForSaveGame><seasonForSaveGame>1</seasonForSaveGame><dayOfMonthForSaveGame>8</dayOfMonthForSaveGame></Farmer>"
        let farm = try CloudFarm(slot, [Data(main.utf8), Data(info.utf8)])
        try store.install(farm, replacing: nil)
        try await sync.apply(.send, to: sync.compare(slot))
        precondition(session.calls.filter { $0 == .cloudClientCommitFileUpload }.count == 2)
        precondition(session.calls.filter { $0 == .cloudClientFileDownload }.count == 2)
        precondition(session.data.count == 2)
        let targets = try await service.catalog().target(slot)
        session.duplicate = true
        try await service.upload(farm, paths: targets.paths) { _ in }
        precondition(session.calls.filter { $0 == .cloudClientCommitFileUpload }.count == 2)
        session.duplicate = false
        session.encrypted = true
        await reject(.transport) { try await service.upload(farm, paths: targets.paths) { _ in } }
        precondition(session.aborts == 1)
        session.encrypted = false

        // Both files have been staged, but the app upload batch is still private.
        func edited(_ cash: String) throws -> CloudFarm {
            try CloudFarm(slot, [main, info].map { Data($0.replacingOccurrences(of: "900", with: cash).utf8) })
        }
        let phone = try edited("901"), pc = try edited("902")
        try store.install(phone, replacing: farm.digest)
        let approved = try await sync.compare(slot)
        precondition(approved.plan == .send)
        session.afterStaging = {
            for (name, bytes) in zip(targets.paths, pc.body) { session.data[name] = bytes }
            session.revision += 1
        }
        await reject(.uncertain) { try await sync.apply(.send, to: approved) }
        precondition(session.aborts == 2 && session.batch.isEmpty)
        precondition(targets.paths.compactMap { session.data[$0] } == pc.body)
        let reopened = FarmSync(store: store, server: service)
        let conflict = try await reopened.compare(slot)
        precondition(conflict.plan == .conflict && conflict.local?.body == phone.body && conflict.cloud?.body == pc.body)

        // A cancelled parent must still abort its staged pair on the same session.
        session.afterStaging = { withUnsafeCurrentTask { $0?.cancel() } }
        let task = Task { @MainActor in try await reopened.apply(.send, to: conflict) }
        await reject(.uncertain) { try await task.value }
        precondition(session.aborts == 3 && session.batch.isEmpty)
        precondition(targets.paths.compactMap { session.data[$0] } == pc.body)
        let final = try await sync.compare(slot)
        precondition(final.plan == .conflict && final.local?.body == phone.body)
        session.deny = true
        await reject(.transport) { _ = try await service.catalog() }
        session.steamID += 1
        await reject(.account) { _ = try await service.catalog() }
        await service.close()
        precondition(service.account == 0 && SteamSignIn.transient == nil)
        print("PASS: cloud permissions, ownership, batch fields, commits, readback, duplicates, abort, competing save, cancellation, refusal and account change")
    }
}
