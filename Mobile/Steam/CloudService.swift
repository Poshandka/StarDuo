import Foundation

@MainActor final class CloudService: FarmCloud {
    private let link = SteamSession()
    private let app = EntitlementGate.app
    private let machine = UInt64.random(in: 1...UInt64(Int64.max))
    private(set) var account: UInt64 = 0
    private var staging = false
    private var closed = false
    var onRetry: ((Int) -> Void)?

    // Keep the same SteamSession. Its CMServerList remembers successful and failed
    // attempts, so reconnecting prefers an untried official endpoint. suspend() also
    // cancels background reconnects, but keeps the session's in-memory sign-in.
    private func read<Value>(_ operation: () async throws -> Value) async throws -> Value {
        guard !staging else { return try await operation() }
        let owner = account
        return try await CloudRetry.run(notice: { onRetry?($0) }, prepare: {
            try cloudCheck(!closed && !staging && account == owner &&
                           (link.steamID == 0 || owner == 0 || link.steamID == owner), .account)
            await link.suspend()
            try cloudCheck(!closed && account == owner, .account)
            link.resume()
        }, operation: operation)
    }

    func login(_ auth: LabAuth) async throws {
        try cloudCheck(!auth.accountName.isEmpty && !auth.refreshToken.isEmpty, .account)
        try cloudCheck(!closed && account == 0, .account)
        var expected: UInt64?
        account = try await read {
            try await signIn(auth)
            let id = link.steamID
            try cloudCheck(expected == nil || expected == id, .account)
            expected = id
            try await verify(id)
            return id
        }
    }

    private func signIn(_ auth: LabAuth) async throws {
        SteamSignIn.transient = (auth.accountName, auth.refreshToken)
        defer { SteamSignIn.transient = nil }
        try await link.connectAndLogin()
        try Task.checkCancellation()
        try cloudCheck(!closed && link.connectionState == .authenticated && link.steamID != 0, .account)
    }

    private func verify(_ id: UInt64) async throws {
        let library = SteamLibraryFetcher(session: link)
        try cloudCheck(try await library.ownedAppIDs().contains(app), .ownership)
        guard let game = try await library.fetchInstallInfo(appID: app),
              EntitlementGate.allows(owned: true, id: game.appID, buildID: game.branchBuildID,
                                     branch: game.branch, folder: game.installDir, hasWindows: game.supportsWindows),
              game.saveFiles.contains(where: { rule in
                  let path = rule.path.replacingOccurrences(of: "\\", with: "/").lowercased()
                      .trimmingCharacters(in: CharacterSet(charactersIn: "/"))
                  return rule.root.lowercased() == "winappdataroaming" &&
                         (path == "stardewvalley/saves" && rule.recursive || path == "stardewvalley/saves/*") &&
                         ["*", "*.*", ""].contains(rule.pattern)
              }) else { throw CloudFailure.rules }
        try Task.checkCancellation()
        try cloudCheck(!closed && link.steamID == id, .account)
    }

    func close() async {
        closed = true
        onRetry = nil
        account = 0
        SteamSignIn.transient = nil
        await link.suspend()
        link.logoff()
    }

    private func rpc(_ method: SteamServiceMethod, _ message: ProtobufEncoder,
                     duplicateOK: Bool = false) async throws -> (Int32, Data) {
        try Task.checkCancellation()
        try cloudCheck(!closed && account != 0, .account)
        try await link.ensureConnected()
        try Task.checkCancellation()
        try cloudCheck(link.connectionState == .authenticated && account == link.steamID && account != 0, .account)
        let response = try await link.callServiceMethodWithResult(method: method, body: message.data, timeout: 30)
        try cloudCheck(account == link.steamID && account != 0, .account)
        if response.eresult == 48 && (method == .cloudGetAppFileChangelist || method == .cloudClientFileDownload) {
            throw SteamError.connectionFailed("TryAnotherCM")
        }
        try cloudCheck([0, 1].contains(response.eresult) || (duplicateOK && response.eresult == 29), .transport)
        return (response.eresult, response.body)
    }

    func catalog() async throws -> CloudCatalog {
        var request = ProtobufEncoder()
        request.writeUInt32(fieldNumber: 1, value: app)
        let (_, data) = try await read { try await rpc(.cloudGetAppFileChangelist, request) }
        return try CloudCatalog(wire: data)
    }

    func download(_ entry: SteamCloudFile) async throws -> Data {
        var request = ProtobufEncoder()
        request.writeUInt32(fieldNumber: 1, value: app)
        request.writeString(fieldNumber: 2, value: entry.path)
        // A signed file URL belongs to one response. Request a fresh ticket on retry.
        return try await read {
            let (_, data) = try await rpc(.cloudClientFileDownload, request)
            let bytes = try await CloudHTTP.download(SteamCloudDownloadInfo.parse(data), entry)
            try cloudCheck(account != 0 && account == link.steamID, .account)
            return bytes
        }
    }

    private func acknowledgement(_ bytes: Data) throws -> UInt64 {
        var response = ProtobufDecoder(bytes)
        while let tag = try response.readTag() {
            if tag.fieldNumber == 1 && tag.wireType == .varint {
                let value = try response.readVarint()
                try cloudCheck(value != 0, .transport)
                return value
            }
            try response.skip(wireType: tag.wireType)
        }
        throw CloudFailure.transport
    }

    private func complete(_ id: UInt64, success: Bool) async throws {
        var request = ProtobufEncoder()
        request.writeUInt32(fieldNumber: 1, value: app)
        request.writeUInt64(fieldNumber: 2, value: id)
        request.writeUInt32(fieldNumber: 3, value: success ? 1 : 2)
        _ = try await rpc(.cloudCompleteAppUploadBatch, request)
    }

    private func send(_ data: Data, path: String, batch: UInt64) async throws {
        let sha = steamDigest(data)
        var part = ProtobufEncoder()
        part.writeUInt32(fieldNumber: 1, value: app)
        part.writeUInt32(fieldNumber: 2, value: UInt32(data.count))
        part.writeUInt32(fieldNumber: 3, value: UInt32(data.count))
        part.writeBytes(fieldNumber: 4, value: sha)
        part.writeUInt64(fieldNumber: 5, value: UInt64(Date().timeIntervalSince1970))
        part.writeString(fieldNumber: 6, value: path)
        part.writeUInt32(fieldNumber: 7, value: UInt32.max)
        part.writeUInt32(fieldNumber: 9, value: link.cellID)
        part.writeUInt64(fieldNumber: 13, value: batch)
        let (status, bytes) = try await rpc(.cloudClientBeginFileUpload, part, duplicateOK: true)
        let reply = try SteamCloudUploadBlock.parse(bytes)
        try cloudCheck(!reply.encrypt, .transport)
        // Deduplication is tentative until readback of the complete pair.
        if SteamCloudUploadBlock.alreadyStored(result: status, blocks: reply.blocks.count) { return }
        try cloudCheck(status != 29, .transport)
        var failed: Error?
        do { try await CloudHTTP.upload(data, blocks: reply.blocks) } catch { failed = error }
        var commit = ProtobufEncoder()
        commit.writeBool(fieldNumber: 1, value: failed == nil)
        commit.writeUInt32(fieldNumber: 2, value: app)
        commit.writeBytes(fieldNumber: 3, value: sha)
        commit.writeString(fieldNumber: 4, value: path)
        let (_, result) = try await rpc(.cloudClientCommitFileUpload, commit)
        if let failed { throw failed }
        try cloudCheck(try acknowledgement(result) == 1, .transport)
    }

    func upload(_ farm: CloudFarm, paths: [String], valid: (CloudUploadPhase) async throws -> Void) async throws {
        try cloudCheck(paths.count == 2, .rules)
        try await stage(Array(zip(paths, farm.body)), valid: valid)
    }

    func uploadInfo(_ data: Data, to target: CloudCatalog.MissingInfo,
                    valid: (CloudUploadPhase) async throws -> Void) async throws {
        try cloudCheck(!data.isEmpty && data.count <= CloudFarm.limit && target.path.hasSuffix("/SaveGameInfo"), .rules)
        try await stage([(target.path, data)], valid: valid)
    }

    private func stage(_ files: [(String, Data)], valid: (CloudUploadPhase) async throws -> Void) async throws {
        // This includes the manifest read between staging and final submission.
        try cloudCheck(!staging, .changed)
        staging = true
        defer { staging = false }
        let owner = account
        var start = ProtobufEncoder()
        start.writeUInt32(fieldNumber: 1, value: app)
        start.writeString(fieldNumber: 2, value: "StarDuo")
        for (path, _) in files { start.writeString(fieldNumber: 3, value: path) }
        start.writeUInt64(fieldNumber: 5, value: machine)
        start.writeUInt64(fieldNumber: 6, value: UInt64(EntitlementGate.build))
        let (_, body) = try await rpc(.cloudBeginAppUploadBatch, start)
        let id = try acknowledgement(body)
        do {
            for (path, data) in files {
                try await valid(.file)
                try await send(data, path: path, batch: id)
            }
            try await valid(.commit)
            try Task.checkCancellation()
        } catch {
            // rpc checks cancellation before sending. Give only the abort its own task
            // and never send it through a signed-out or replaced session.
            await Task { @MainActor in
                guard self.account == owner, self.link.steamID == owner,
                      self.link.connectionState == .authenticated else { return }
                try? await self.complete(id, success: false)
            }.value
            throw error
        }
        try await complete(id, success: true)
    }
}
