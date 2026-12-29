import Foundation

enum EntitlementGate {
    static let app: UInt32 = 413150
    static let build: UInt32 = 16826371
    static func allows(owned: Bool, id: UInt32, buildID: UInt32, branch: String, folder: String, hasWindows: Bool) -> Bool {
        owned && id == app && buildID == build && branch == "public" && folder == "Stardew Valley" && hasWindows
    }
    // Only pass Steam's own QR universal link to the official app. No browser fallback.
    static func allowedLink(_ text: String) -> URL? {
        guard let url=URL(string:text),url.scheme=="https",url.host=="s.team",
              url.user==nil,url.password==nil,url.port==nil,url.fragment==nil,
              url.path.hasPrefix("/q/"),url.pathComponents.count>=4 else { return nil }
        return url
    }
}
