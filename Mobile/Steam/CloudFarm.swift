import Foundation
import CryptoKit

enum CloudFailure: String, Error {
    case account = "Steam 授权已失效，请退出后重新登录。"
    case ownership = "请用拥有星露谷物语的 Steam 账号登录。"
    case rules = "未能确认 Steam 的存档范围或游戏版本，已停止同步。"
    case listing = "云端清单不完整，请稍后重新获取。"
    case ambiguous = "农场编号或目录有冲突，请先核对同名存档和备份。"
    case cloudMain = "Steam 清单中没有可用的主存档。请在原设备检查存档并确认同步完成。"
    case repairUnverified = "未能核实修复结果。请刷新清单后再比较，暂勿重复上传。"
    case cloudInfo = "Steam 清单中没有可用的 SaveGameInfo。请在原设备检查存档并确认同步完成。"
    case cloudPair = "Steam 清单中的主存档和 SaveGameInfo 都不可用。请在原设备检查存档和备份。"
    case partial = "缺少主存档或 SaveGameInfo，已保留原件。请在原设备完整保存后重试。"
    case invalid = "存档损坏、两份文件不匹配或版本过新，请在原设备检查。"
    case unsafe = "存档路径、文件类型或大小不受支持。"
    case changed = "同步期间存档有变化，请刷新并重新比较。"
    case integrity = "Steam 文件校验失败，请重新比较。"
    case transport = "Steam 未能完成传输，请检查连接后重新比较。"
    case uncertain = "本次上传尚未核实，请重新比较两端进度，暂勿在其他设备继续。"
    case write = "无法安全保存文件，请检查本机可用空间与文件权限。"
    case conflict = "两端进度已有变化，已暂停自动上传。请重开应用比较存档。"
}

func cloudCheck(_ condition: Bool, _ error: CloudFailure) throws {
    if !condition { throw error }
}

func cloudHash(_ data: Data) -> String {
    SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
}

// The Steam manifest specifies SHA-1 of the uncompressed file.
func steamDigest(_ data: Data) -> Data { Data(Insecure.SHA1.hash(data: data)) }

struct FarmSlot: Hashable, Sendable {
    let name: String
    let id: UInt64
    var names: [String] { [name, "SaveGameInfo"] }

    init?(_ name: String) {
        guard let divider = name.lastIndex(of: "_"), !name.hasPrefix("."), name.utf8.count <= 230,
              name.rangeOfCharacter(from: CharacterSet(charactersIn: "/\\:").union(.controlCharacters)) == nil,
              !name.unicodeScalars.contains(where: { $0.properties.isBidiControl }),
              let id = UInt64(name[name.index(after: divider)...]), id > 0, name.hasSuffix("_\(id)") else { return nil }
        self.name = name
        self.id = id
    }
}

struct FarmProgress: Equatable, Sendable {
    let player: Int64
    let year, season, day, gold: Int
    var date: Int { (year * 4 + season) * 28 + day }
    private var seasonName: String { ["春", "夏", "秋", "冬"][season] }
    var dateLabel: String { "第\(year)年 · \(seasonName)\(day)日" }
    // Used in on-disk backup names. Keep it independent of the compact UI date.
    var summary: String { "第 \(year) 年 · \(seasonName) \(day) 日 · \(gold) 金" }
}

struct CloudFarm: Sendable {
    static let limit = 64 << 20
    let slot: FarmSlot
    let body: [Data]
    let progress: FarmProgress
    let digest: String

    init(_ slot: FarmSlot, _ data: [Data]) throws {
        try cloudCheck(data.count == 2, .partial)
        let main = try FarmXML(main: true).read(data[0], slot: slot)
        let info = try FarmXML(main: false).read(data[1], slot: slot)
        try cloudCheck(main.progress == info.progress && main.name == info.name && main.farm == info.farm, .invalid)
        self.slot = slot
        body = data
        progress = main.progress
        digest = cloudHash(data[0]) + cloudHash(data[1])
    }
}

// Parse to the end, retaining only the root fields and the host farmer, never farmhands or nested NPCs.
private final class FarmXML: NSObject, XMLParserDelegate {
    let main: Bool
    var stack = [String]()
    var fields = [String: String]()
    var current: String?
    var sawPlayer = false
    init(main: Bool) { self.main = main }

    func parser(_ parser: XMLParser, didStartElement tag: String, namespaceURI: String?,
                qualifiedName: String?, attributes: [String: String]) {
        guard stack.count < 160, current == nil else { parser.abortParsing(); return }
        if stack.isEmpty && tag != (main ? "SaveGame" : "Farmer") { parser.abortParsing(); return }
        stack.append(tag)
        guard stack.count <= (main ? 3 : 2) else { return }
        if main && stack.count == 2 && tag == "player" {
            if sawPlayer { parser.abortParsing(); return }
            sawPlayer = true
        }
        let inFarmer = main ? (stack.count == 3 && stack[1] == "player") : stack.count == 2
        let dateFields = main ? ["uniqueIDForThisGame", "year", "dayOfMonth", "currentSeason"] :
                                ["yearForSaveGame", "dayOfMonthForSaveGame", "seasonForSaveGame"]
        if (inFarmer && ["UniqueMultiplayerID", "farmName", "name", "money"].contains(tag)) ||
           (stack.count == 2 && (tag == "gameVersion" || dateFields.contains(tag))) {
            guard fields[tag] == nil else { parser.abortParsing(); return }
            fields[tag] = ""
            current = tag
        }
    }

    func parser(_ parser: XMLParser, foundCharacters text: String) {
        if let tag = current {
            fields[tag, default: ""] += text
            if fields[tag]!.utf8.count > 512 { parser.abortParsing() }
        }
    }

    func parser(_ parser: XMLParser, didEndElement tag: String, namespaceURI: String?, qualifiedName: String?) {
        if stack.popLast() != tag { parser.abortParsing() }
        current = nil
    }

    func read(_ data: Data, slot: FarmSlot) throws -> (progress: FarmProgress, name: String, farm: String) {
        try cloudCheck(!data.isEmpty && data.count <= CloudFarm.limit && !data.prefix(128).contains(0) &&
            data.range(of: Data("<!DOCTYPE".utf8)) == nil && data.range(of: Data("<!ENTITY".utf8)) == nil, .invalid)
        let parser = XMLParser(data: data)
        parser.delegate = self
        parser.externalEntityResolvingPolicy = .never
        try cloudCheck(parser.parse() && parser.parserError == nil && stack.isEmpty, .invalid)
        if main { try cloudCheck(fields["uniqueIDForThisGame"] == String(slot.id), .invalid) }
        let version = (fields["gameVersion"] ?? "").components(separatedBy: ".").prefix(3).compactMap { UInt($0) }
        let seasonIndex = main ? ["spring", "summer", "fall", "winter"].firstIndex(of: fields["currentSeason"] ?? "")
                               : Int(fields["seasonForSaveGame"] ?? "")
        guard version.count == 3, ![1, 6, 15].lexicographicallyPrecedes(version),
              let name = fields["name"], !name.isEmpty, let farm = fields["farmName"],
              let player = Int64(fields["UniqueMultiplayerID"] ?? ""), player != 0,
              let season = seasonIndex, (0...3).contains(season),
              let year = Int(fields[main ? "year" : "yearForSaveGame"] ?? ""), (1...99999).contains(year),
              let day = Int(fields[main ? "dayOfMonth" : "dayOfMonthForSaveGame"] ?? ""), (1...28).contains(day),
              let gold = Int(fields["money"] ?? "") else { throw CloudFailure.invalid }
        return (FarmProgress(player: player, year: year, season: season, day: day, gold: gold), name, farm)
    }
}
