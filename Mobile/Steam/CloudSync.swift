import Foundation

enum CloudUploadPhase { case file, commit }

@MainActor protocol FarmCloud: AnyObject {
    var account: UInt64 { get }
    func catalog() async throws -> CloudCatalog
    func download(_ entry: SteamCloudFile) async throws -> Data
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

@MainActor final class FarmSync {
    let store: CloudStore
    let server: FarmCloud
    private var busy = false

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

    func compare(_ slot: FarmSlot) async throws -> CloudComparison {
        try cloudCheck(!busy, .changed)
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
