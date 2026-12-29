// Minimal host for the upstream SwiftSteam module, no token store or account logging.
import Foundation
enum SteamLog {
    static let tracing = false
    static func trace(_ message: @autoclosure () -> String) {}
    static func event(_ message: @autoclosure () -> String) {}
}
enum MadeiraConfig {
    static func flag(_ key: String, fallback: Bool = true) -> Bool { fallback }
    static func get(_ key: String) -> String? { nil }
    static func set(_ key: String, _ value: String?) {}
}
enum SteamSignIn {
    @MainActor static var transient: (accountName:String, refreshToken:String)?
    @MainActor static func credentialsForDock() -> (accountName:String, refreshToken:String)? { transient }
    static func flag(_ key: String, default fallback: Bool) -> Bool { key=="MADEIRA_STEAM_CM_LIST_CACHE" ? false:fallback }
}
enum ExternalStoragePath {
    static func components(_ path: String) throws -> [String] { throw CocoaError(.fileReadNoPermission) }
}
