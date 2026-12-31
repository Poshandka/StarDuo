import Foundation

// Only initial QR generation, CM login/verification and reads opt in. Never retry a
// password, a poll that consumed a confirmation, or a potentially committed write.
@MainActor enum CloudRetry {
    static let limit = 2

    static func transient(_ error: Error) -> Bool {
        switch error {
        case SteamError.disconnected, SteamError.noServersAvailable,
             SteamError.connectionFailed("TryAnotherCM"): return true
        default: return LabNetwork.retryable(LabNetwork.diagnostic(error))
        }
    }

    static func run<Value>(notice: (Int) -> Void, prepare: () async throws -> Void = {},
                           operation: () async throws -> Value) async throws -> Value {
        var retries = 0
        while true {
            try Task.checkCancellation()
            do {
                let value = try await operation()
                try Task.checkCancellation()
                return value
            } catch {
                try Task.checkCancellation()
                guard retries < limit, transient(error) else { throw error }
                retries += 1
                notice(retries)
                try await Task.sleep(nanoseconds: UInt64(retries) * 800_000_000)
                try Task.checkCancellation()
                try await prepare()
            }
        }
    }
}
