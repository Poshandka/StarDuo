import Foundation

// Extract only the top-level player. All writes require a separate, confirmed repair.
// Preserve the full host farmer, including nested data. Never select a farmhand or NPC.
private final class PlayerReader: NSObject, XMLParserDelegate {
    var path: [String] = []
    var namespaces: [String:String] = [:]
    var fields: [String:String] = [:]
    var sawPlayer = false
    var playerVersion = false
    var rejected = false
    var info = "<?xml version=\"1.0\" encoding=\"utf-8\"?>"
    var replaced = Set<String>()
    let dates = ["yearForSaveGame", "seasonForSaveGame", "dayOfMonthForSaveGame", "saveTime"]

    private func escape(_ s: String) -> String {
        s.replacingOccurrences(of: "&", with: "&amp;").replacingOccurrences(of: "<", with: "&lt;")
            .replacingOccurrences(of: ">", with: "&gt;").replacingOccurrences(of: "\"", with: "&quot;")
            .replacingOccurrences(of: "\r", with: "&#13;").replacingOccurrences(of: "\n", with: "&#10;")
            .replacingOccurrences(of: "\t", with: "&#9;")
    }

    private func reject(_ parser: XMLParser) {
        rejected = true
        parser.abortParsing()
    }

    private func append(_ text: String, _ parser: XMLParser) {
        info += text
        if info.utf8.count > CloudFarm.limit { reject(parser) }
    }

    func parser(_ parser: XMLParser, didStartElement tag: String, namespaceURI: String?,
                qualifiedName: String?, attributes: [String: String]) {
        guard path.count < 160, !Task.isCancelled else { reject(parser); return }
        path.append(tag)
        if path.count == 1 {
            guard tag == "SaveGame" else { reject(parser); return }
            namespaces = attributes.filter { $0.key == "xmlns" || $0.key.hasPrefix("xmlns:") }
            return
        }
        if path[1] != "player" {
            if path.count == 2 && ["year", "dayOfMonth", "currentSeason", "gameVersion"].contains(tag) {
                guard fields[tag] == nil else { reject(parser); return }
                fields[tag] = ""
            }
            return
        }
        if path.count == 2 {
            guard !sawPlayer, attributes["xsi:nil"] == nil, attributes["xsi:type"] == nil || attributes["xsi:type"] == "Farmer" else { reject(parser); return }
            sawPlayer = true
        }
        if path.count == 3 && tag == "gameVersion" { playerVersion = true }
        if path.count >= 3 && dates.contains(path[2]) {
            if path.count != 3 || !replaced.insert(tag).inserted { reject(parser) }
            return
        }
        let attrs = path.count == 2 ? namespaces.merging(attributes) { _, value in value } : attributes
        append("<" + (path.count == 2 ? "Farmer" : tag), parser)
        for key in attrs.keys.sorted() {
            append(" " + key + "=\"" + escape(attrs[key]!) + "\"", parser)
        }
        append(">", parser)
    }

    func parser(_ parser: XMLParser, foundCharacters text: String) {
        guard path.count >= 2 else { return }
        if path[1] == "player" {
            if path.count < 3 || !dates.contains(path[2]) { append(escape(text), parser) }
        } else if path.count == 2, let field = fields[path[1]] {
            guard field.utf8.count + text.utf8.count <= 32 else { reject(parser); return }
            fields[path[1]] = field + text
        }
    }

    func parser(_ parser: XMLParser, foundCDATA bytes: Data) {
        guard let text = String(data: bytes, encoding: .utf8) else { reject(parser); return }
        self.parser(parser, foundCharacters: text)
    }

    func parser(_ parser: XMLParser, didEndElement tag: String, namespaceURI: String?, qualifiedName: String?) {
        if path.count > 2 && path[1] == "player" && !dates.contains(path[2]) { append("</" + tag + ">", parser) }
        if path.popLast() != tag { reject(parser) }
    }
}

enum RebuildInfo {
    static func pair(_ main: Data, slot: FarmSlot, timestamp: UInt64) throws -> CloudFarm {
        try Task.checkCancellation()
        try cloudCheck(!main.isEmpty && main.count <= CloudFarm.limit && !main.prefix(128).contains(0) &&
                       main.range(of: Data("<!DOCTYPE".utf8)) == nil && main.range(of: Data("<!ENTITY".utf8)) == nil, .invalid)
        let parser = XMLParser(data: main)
        parser.externalEntityResolvingPolicy = .never
        let reader = PlayerReader()
        parser.delegate = reader
        let ok = parser.parse()
        try Task.checkCancellation()
        guard ok, !reader.rejected, parser.parserError == nil, reader.path.isEmpty, reader.sawPlayer,
              let year = Int(reader.fields["year"] ?? ""), (1...99999).contains(year),
              let day = Int(reader.fields["dayOfMonth"] ?? ""), (1...28).contains(day),
              let season = ["spring","summer","fall","winter"].firstIndex(of: reader.fields["currentSeason"] ?? "")
        else { throw CloudFailure.invalid }
        // Sorting hint only. The original timestamp is assigned after the main file is written.
        let epoch: UInt64 = 1_340_323_200
        let minutes = (max(epoch, timestamp) - epoch) / 60
        try cloudCheck(minutes <= UInt64(Int32.max), .invalid)
        let values = [year, season, day, Int(minutes)]
        for (key, number) in zip(reader.dates, values) {
            reader.info += "<\(key)>\(number)</\(key)>"
        }
        if !reader.playerVersion {
            guard let version = reader.fields["gameVersion"], version.utf8.allSatisfy({ $0 == 46 || (48...57).contains($0) })
            else { throw CloudFailure.invalid }
            reader.info += "<gameVersion>\(version)</gameVersion>"
        }
        reader.info += "</Farmer>"
        let info = Data(reader.info.utf8)
        try cloudCheck(info.count <= CloudFarm.limit, .unsafe)
        return try CloudFarm(slot, [main, info])
    }
}
