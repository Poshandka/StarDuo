import Foundation

enum CloudUploadPhase { case file, commit }

@MainActor protocol FarmCloud: AnyObject {
    var account: UInt64 { get }
    func catalog() async throws -> CloudCatalog
    func download(_ entry: SteamCloudFile) async throws -> Data
    func uploadInfo(_ data: Data, to target: CloudCatalog.MissingInfo,
                    valid: (CloudUploadPhase) async throws -> Void) async throws
    func upload(_ farm: CloudFarm, paths: [String], valid: (CloudUploadPhase) async throws -> Void) async throws
}

enum CloudPlan: Equatable {
    case same, send, receive, conflict

    static func decide(local: String?, cloud: String?, base: String?) -> Self {
        if local == cloud { return .same }
        if local == nil || local == base && cloud != nil { return .receive }
        if cloud == nil || cloud == base { return .send }
        return .conflict
    }
}

// Approvals are tied to the exact account, local bytes, full manifest and sync history shown.
struct CloudComparison: Sendable {
    let slot: FarmSlot
    let account: UInt64
    let snapshot: CloudCatalog
    let record: CloudRecord
    let local, cloud: CloudFarm?
    let plan: CloudPlan
    let writable: Bool
}

// One confirmation authorizes exactly one missing file on the displayed snapshot.
// A local farm is never replaced by this operation.
struct CloudRepair: Sendable {
    fileprivate let id = UUID()
    fileprivate let account: UInt64
    fileprivate let snapshot: CloudCatalog
    fileprivate let record: CloudRecord
    fileprivate let localDigest: String?
    let farm: CloudFarm
    var downloadsCopy: Bool { localDigest == nil }
}

@MainActor final class FarmSync {
    let store: CloudStore
    let server: FarmCloud
    private var busy = false
    private var pendingRepair: UUID?

    init(store: CloudStore, server: FarmCloud) {
        self.store = store
        self.server = server
    }

    private func fetch(_ slot: FarmSlot, _ catalog: CloudCatalog) async throws -> CloudFarm? {
        let target = try catalog.target(slot)
        guard !target.entries.isEmpty else { return nil }
        var body = [Data]()
        for entry in target.entries {
            try Task.checkCancellation()
            let data = try await server.download(entry)
            try cloudCheck(data.count == entry.size && steamDigest(data) == entry.sha, .integrity)
            body.append(data)
        }
        return try await Task.detached(priority: .utility) { [body] in try CloudFarm(slot, body) }.value
    }

    private func checkLocal(_ comparison: CloudComparison) async throws {
        try Task.checkCancellation()
        try cloudCheck(server.account == comparison.account, .account)
        let slot = comparison.slot
        let current = try await Task.detached(priority: .utility) { [store] in try store.localDigest(slot) }.value
        try cloudCheck(server.account == comparison.account, .account)
        try cloudCheck(current == comparison.local?.digest, .changed)
        try Task.checkCancellation()
    }

    func previewRepair(_ slot: FarmSlot, from list: CloudCatalog) async throws -> CloudRepair {
        try cloudCheck(!busy, .changed)
        busy = true
        pendingRepair = nil
        defer { busy = false }
        let owner = server.account
        guard owner != 0, let source = list.repairSource(slot) else { throw CloudFailure.rules }
        try Task.checkCancellation()
        try cloudCheck(try await server.catalog() == list && server.account == owner, .changed)
        let bytes = try await server.download(source.main)
        try cloudCheck(bytes.count == source.main.size && steamDigest(bytes) == source.main.sha, .integrity)
        try Task.checkCancellation()
        let reconstruction = Task.detached(priority: .utility) {
            try RebuildInfo.pair(bytes, slot: slot, timestamp: source.main.timestamp)
        }
        let pair = try await withTaskCancellationHandler {
            try await reconstruction.value
        } onCancel: { reconstruction.cancel() }
        let local = try await Task.detached(priority: .utility) { [store] in try store.local(slot) }.value
        if let local { try cloudCheck(local.progress.player == pair.progress.player, .ambiguous) }
        try cloudCheck(try await server.catalog() == list && server.account == owner, .changed)
        try Task.checkCancellation()
        let preview = CloudRepair(account: owner, snapshot: list, record: try store.record(slot, owner),
                                  localDigest: local?.digest, farm: pair)
        pendingRepair = preview.id
        return preview
    }

    private func checkRepair(_ item: CloudRepair, against list: CloudCatalog) async throws {
        let slot = item.farm.slot
        try Task.checkCancellation()
        try cloudCheck(item.account == server.account, .account)
        let digest = try await Task.detached(priority: .utility) { [store] in try store.localDigest(slot) }.value
        try cloudCheck(digest == item.localDigest, .changed)
        try cloudCheck(try await server.catalog() == list, .changed)
        try cloudCheck(item.account == server.account, .account)
        try cloudCheck(try store.record(slot, item.account) == item.record, .changed)
        try Task.checkCancellation()
    }

    func confirmRepair(_ item: CloudRepair) async throws -> CloudCatalog {
        guard !busy, pendingRepair == item.id, let source = item.snapshot.repairSource(item.farm.slot)
        else { throw CloudFailure.changed }
        pendingRepair = nil
        busy = true
        defer { busy = false }
        let pair = item.farm
        try await checkRepair(item, against: item.snapshot)
        try await Task.detached(priority: .utility) { [store] in try store.archive(pair) }.value
        try await checkRepair(item, against: item.snapshot)
        let after: CloudCatalog
        let verified: CloudFarm
        do {
            try await server.uploadInfo(pair.body[1], to: source) { _ in
                try await self.checkRepair(item, against: item.snapshot)
            }
            after = try await server.catalog()
            try cloudCheck(server.account == item.account, .account)
            try after.verifyRepair(from: item.snapshot, farm: pair)
            guard let echoed = try await fetch(pair.slot, after), echoed.digest == pair.digest
            else { throw CloudFailure.integrity }
            verified = echoed
            try await checkRepair(item, against: after)
        } catch {
            // Never replay a write if the acknowledgement or final read was lost.
            throw CloudFailure.repairUnverified
        }
        if item.downloadsCopy {
            try await Task.detached(priority: .userInitiated) { [store] in
                try store.install(verified, replacing: nil)
            }.value
            try store.setRecord(CloudRecord(base: verified.digest), pair.slot, item.account)
        }
        return after
    }

    func compare(_ slot: FarmSlot) async throws -> CloudComparison {
        try cloudCheck(!busy, .changed)
        pendingRepair = nil
        busy = true
        defer { busy = false }
        let account = server.account
        let snapshot = try await server.catalog()
        let target = try snapshot.target(slot)
        let local = try await Task.detached(priority: .utility) { [store] in try store.local(slot) }.value
        let cloud = try await fetch(slot, snapshot)
        try cloudCheck(local != nil || cloud != nil, .changed)
        if let local, let cloud { try cloudCheck(local.progress.player == cloud.progress.player, .ambiguous) }
        try cloudCheck(try await server.catalog() == snapshot && server.account == account, .changed)
        let latest = try await Task.detached(priority: .utility) { [store] in try store.localDigest(slot) }.value
        try cloudCheck(server.account == account, .account)
        try cloudCheck(latest == local?.digest, .changed)
        try Task.checkCancellation()
        var record = try store.record(slot, account)
        // After a lost acknowledgement, only an actual download can prove what was stored.
        if let attempted = record.attempted, cloud?.digest == attempted {
            record = CloudRecord(base: attempted)
            try store.setRecord(record, slot, account)
        }
        var plan = CloudPlan.decide(local: local?.digest, cloud: cloud?.digest, base: record.base)
        if plan == .same {
            record = CloudRecord(base: cloud?.digest)
            try store.setRecord(record, slot, account)
        } else if let local, let cloud, plan == .conflict || record.attempted != nil {
            plan = .conflict
            try await Task.detached(priority: .utility) { [store] in
                try store.archive(local)
                try store.archive(cloud)
            }.value
        }
        return CloudComparison(slot: slot, account: account, snapshot: snapshot, record: record,
                               local: local, cloud: cloud, plan: plan, writable: target.writable)
    }

    func apply(_ direction: CloudPlan, to comparison: CloudComparison) async throws {
        try cloudCheck(!busy && (direction == .receive || direction == .send) &&
                       (comparison.plan == .conflict || comparison.plan == direction), .changed)
        busy = true
        defer { busy = false }
        let slot = comparison.slot
        let snapshot = comparison.snapshot
        let account = comparison.account
        let target = try snapshot.target(slot)
        try await checkLocal(comparison)
        try cloudCheck(try store.record(slot, account) == comparison.record, .changed)
        if direction == .receive, let cloud = comparison.cloud {
            try cloudCheck(try await server.catalog() == snapshot && server.account == account, .changed)
            try cloudCheck(try store.record(slot, account) == comparison.record, .changed)
            try Task.checkCancellation()
            try await Task.detached(priority: .userInitiated) { [store] in
                try store.install(cloud, replacing: comparison.local?.digest)
            }.value
            try store.setRecord(CloudRecord(base: cloud.digest), slot, account)
        } else if direction == .send, let local = comparison.local {
            try cloudCheck(target.writable, .rules)
            if let old = comparison.cloud {
                try await Task.detached(priority: .utility) { [store] in try store.archive(old) }.value
            }
            try cloudCheck(try await server.catalog() == snapshot && server.account == account, .changed)
            try await checkLocal(comparison)
            try cloudCheck(try store.record(slot, account) == comparison.record, .changed)
            let pending = CloudRecord(base: comparison.record.base, attempted: local.digest)
            try store.setRecord(pending, slot, account)
            do {
                try await server.upload(local, paths: target.paths) { phase in
                    // A PC can save while the two files are staged. Reading our own bytes
                    // after committing would no longer reveal the overwritten version.
                    if phase == .commit {
                        try cloudCheck(try await self.server.catalog() == snapshot, .changed)
                    }
                    try await self.checkLocal(comparison)
                    try cloudCheck(try self.store.record(slot, account) == pending, .changed)
                }
                let after = try await server.catalog()
                try after.verifyUpdate(from: snapshot, sent: local)
                let echoed = try await fetch(slot, after)
                try cloudCheck(echoed?.digest == local.digest, .integrity)
                try cloudCheck(try await server.catalog() == after && server.account == account, .changed)
                try cloudCheck(try store.record(slot, account) == pending, .changed)
                try store.setRecord(CloudRecord(base: local.digest), slot, account)
            } catch {
                // A failed response does not prove a failed commit. Never resubmit this batch blindly.
                throw CloudFailure.uncertain
            }
            try await checkLocal(comparison)
        } else {
            throw CloudFailure.changed
        }
    }

    // No local replacement while playing. Opt-in covers exactly one already matching farm,
    // and only a new, complete overnight pair matching the game's current day.
    func overnight(_ slot: FarmSlot, player: Int64, date: Int) async throws -> FarmProgress {
        let match = try await compare(slot)
        guard let local = match.local, let cloud = match.cloud, local.progress.player == player,
              local.progress.date == date, match.record.attempted == nil else { throw CloudFailure.conflict }
        if match.plan == .same { return local.progress }
        guard match.plan == .send, match.record.base == cloud.digest, local.progress.date > cloud.progress.date
        else { throw CloudFailure.conflict }
        try await apply(.send, to: match)
        return local.progress
    }
}
