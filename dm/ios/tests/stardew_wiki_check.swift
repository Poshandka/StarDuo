// SPDX-License-Identifier: GPL-3.0-or-later
import Foundation

@main struct StardewWikiCheck {
    static let version = "1.6.15"

    static func main() throws {
        let stone: [String: Any] = ["id": "(O)390", "category": "item", "name": "石头",
                                   "aliases": ["Stone"], "facts": []]
        let marker: [String: Any] = ["id": "(BC)390", "category": "item", "name": "石头",
                                    "aliases": ["Marker"], "facts": []]
        let eel: [String: Any] = ["id": "(O)148", "category": "fish", "name": "鳗鱼", "aliases": ["Eel"],
            "facts": [], "catches": [["place": "海滩", "seasons": [0, 2], "weather": "rain", "hours": [[1600, 2600]]]]]
        let entries = [stone, marker, eel]
        func pack(_ entries: [[String: Any]]) throws -> Data {
            try JSONSerialization.data(withJSONObject: ["format": "stardew-duo-wiki", "schema": 1,
                                                         "gameVersion": version, "revision": 1, "entries": entries])
        }
        let valid = try pack(entries)
        let catalog = try StardewWikiCatalog(data: valid, gameVersion: version)
        precondition(catalog.entry(StardewWikiReference(id: "(BC)390", title: "石头"))?.id == "(BC)390")
        precondition(catalog.entry(StardewWikiReference(title: "石头")) == nil)
        precondition(catalog.search("  ＥｅＬ  ", category: .fish).map(\.id) == ["(O)148"])
        precondition(catalog.search("海滩", category: .fish).map(\.id) == ["(O)148"])
        let rule = catalog.search("鳗", category: .fish).first!.catches!.first!
        precondition(rule.matches(season: 2, weather: .rain, hours: 1600..<1601))
        precondition(rule.matches(season: 0, weather: .rain, hours: 2550..<2551))
        precondition(!rule.matches(season: 0, weather: .rain, hours: 2600..<2601))
        precondition(!rule.matches(season: 1, weather: .rain, hours: nil))
        precondition(!rule.matches(season: 0, weather: .sun, hours: nil))
        precondition((try? StardewWikiCatalog(data: valid, gameVersion: "1.5")) == nil)
        let duplicate = try pack(entries + [stone])
        precondition((try? StardewWikiCatalog(data: duplicate, gameVersion: version)) == nil)
        var badFish = eel
        badFish["catches"] = [["place": "海滩", "seasons": [0], "weather": "rain", "hours": [[1800]]]]
        let malformed = try pack([badFish])
        precondition((try? StardewWikiCatalog(data: malformed, gameVersion: version)) == nil)
        var ingredient = stone
        ingredient["ingredientIn"] = ["craft:Path"]
        let path: [String: Any] = ["id": "(O)Path", "category": "item", "name": "石路",
            "aliases": [], "facts": [], "sources": [["title": "制作"]]]
        let recipe: [String: Any] = ["id": "craft:Path", "kind": "craft", "product": "(O)Path",
            "amount": 2, "ingredients": [["target": "(O)390", "label": "石头", "amount": 3]], "unlocks": []]
        func linkedPack(_ entries: [[String: Any]]) throws -> Data {
            try JSONSerialization.data(withJSONObject: ["format": "stardew-duo-wiki", "schema": 2,
                "gameVersion": version, "revision": 2, "entries": entries, "recipes": [recipe]])
        }
        let linked = try StardewWikiCatalog(data: linkedPack([ingredient, path]), gameVersion: version)
        precondition(linked.recipes(using: linked.entry(id: "(O)390")!).first?.product == "(O)Path")
        precondition(linked.recipes(for: linked.entry(id: "(O)Path")!).first?.ingredients.first?.amount == 3)
        precondition((try? StardewWikiCatalog(data: linkedPack([path]), gameVersion: version)) == nil)
        var brokenLink = ingredient
        brokenLink["quests"] = [["title": "Missing", "target": "quest:missing"]]
        precondition((try? StardewWikiCatalog(data: linkedPack([brokenLink, path]), gameVersion: version)) == nil)
        if let path = CommandLine.arguments.dropFirst().first {
            let file = URL(fileURLWithPath: path)
            let real = try StardewWikiCatalog(data: Data(contentsOf: file), gameVersion: version)
            let parsnip = real.entry(id: "(O)24")!
            precondition(parsnip.name == "防风草")
            precondition(parsnip.sources?.contains { $0.target == "(O)472" } == true)
            precondition(parsnip.uses?.contains { $0.target == "(O)342" } == true)
            precondition(parsnip.quests?.contains { $0.target == "quest:6" } == true)
            precondition(real.entry(id: "quest:6")?.uses?.contains { $0.target == parsnip.id } == true)
            let soup = real.recipes(using: parsnip).first { $0.product == "(O)199" }!
            precondition(soup.ingredients.map(\.amount) == [1, 1, 1])
            precondition(soup.ingredients.map(\.target) == ["(O)24", nil, "(O)419"])
            let chest = real.recipes(for: real.entry(id: "(BC)130")!).first!
            precondition(chest.ingredients.first?.target == "(O)388" && chest.ingredients.first?.amount == 50)
            precondition(real.entry(id: "(O)390")?.quests?.contains { $0.target == "quest:order:Robin2" } == true)
            precondition(real.entry(id: "(O)472")?.sources?.contains { $0.title == "皮埃尔的杂货店" } == true)
            precondition(real.entry(StardewWikiReference(id: "npc:Leah", title: ""))?.name == "莉亚")
            precondition(real.search("", category: .fish).count >= 70)
            precondition(real.search("开始", category: .quest).contains { $0.id == "quest:6" })
        }
        print("Stardew encyclopedia identities, search, recipes, quest links and catch rules passed.")
    }
}
