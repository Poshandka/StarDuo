// SPDX-License-Identifier: GPL-3.0-or-later
import Combine
import Foundation

enum StardewWikiCategory: String, Decodable, CaseIterable {
    case item, villager, fish, quest

    var title: String {
        switch self {
        case .item: return "物品"
        case .villager: return "村民"
        case .fish: return "鱼类"
        case .quest: return "任务"
        }
    }
}

enum StardewWikiWeather: String, Decodable, CaseIterable {
    case any, sun, rain

    var title: String {
        switch self {
        case .any: return "不限天气"
        case .sun: return "非雨天"
        case .rain: return "雨天"
        }
    }
}

struct StardewWikiCatch: Decodable, Equatable {
    let place: String
    let seasons: [Int]
    let weather: StardewWikiWeather
    let hours: [[Int]]
    let note: String?
    let special: Bool?

    func matches(season: Int?, weather: StardewWikiWeather, hours filterHours: Range<Int>?) -> Bool {
        if let season, !seasons.isEmpty, !seasons.contains(season) { return false }
        if weather != .any && self.weather != .any && weather != self.weather { return false }
        if let filterHours, !hours.isEmpty {
            return hours.contains { ($0[0]..<$0[1]).overlaps(filterHours) }
        }
        return true
    }
}

struct StardewWikiFact: Decodable {
    let label: String
    let value: String
}

struct StardewWikiRelation: Decodable {
    let title: String
    let detail: String?
    let target: String?
}

struct StardewWikiIngredient: Decodable {
    let label: String
    let amount: Int
    let target: String?
}

struct StardewWikiRecipe: Decodable, Identifiable {
    enum Kind: String, Decodable {
        case craft, cook

        var title: String { self == .craft ? "制作" : "烹饪" }
    }

    let id: String
    let kind: Kind
    let product: String
    let amount: Int
    let ingredients: [StardewWikiIngredient]
    let unlocks: [String]
}

struct StardewWikiEntry: Decodable, Identifiable {
    let id: String
    let category: StardewWikiCategory
    let name: String
    let aliases: [String]
    let facts: [StardewWikiFact]
    let icon: Int?
    let catches: [StardewWikiCatch]?
    let summary: String?
    let sources: [StardewWikiRelation]?
    let uses: [StardewWikiRelation]?
    let quests: [StardewWikiRelation]?
    let ingredientIn: [String]?
}

struct StardewWikiReference: Equatable {
    var id: String? = nil
    let title: String
}

struct StardewWikiCatalog {
    static let maxBytes = 4 * 1024 * 1024
    static let seasons = ["春季", "夏季", "秋季", "冬季"]

    private struct Pack: Decodable {
        let schema: Int
        let format: String
        let gameVersion: String
        let revision: Int
        let entries: [StardewWikiEntry]
        let recipes: [StardewWikiRecipe]?
    }
    enum Failure: LocalizedError {
        case invalid, incompatible

        var errorDescription: String? {
            switch self {
            case .invalid: return "无法读取离线百科资料。"
            case .incompatible: return "百科资料包与当前游戏版本不匹配。"
            }
        }
    }

    let gameVersion: String
    let revision: Int
    private let entries: [StardewWikiEntry]
    private let byID: [String: StardewWikiEntry]
    private let searchTerms: [[String]]
    private let recipesByID: [String: StardewWikiRecipe]
    private let recipesByProduct: [String: [StardewWikiRecipe]]

    init(data: Data, gameVersion: String) throws {
        guard data.count <= Self.maxBytes, let pack = try? JSONDecoder().decode(Pack.self, from: data),
              (1...2).contains(pack.schema), pack.format == "stardew-duo-wiki", pack.revision > 0,
              (1...4096).contains(pack.entries.count) else { throw Failure.invalid }
        guard pack.gameVersion == gameVersion else { throw Failure.incompatible }
        var byID: [String: StardewWikiEntry] = [:]
        for entry in pack.entries {
            guard !entry.id.isEmpty, entry.id.count <= 100, !entry.name.isEmpty, entry.name.count <= 120,
                  entry.aliases.count <= 32, entry.facts.count <= 20, byID[entry.id] == nil,
                  entry.icon.map({ (0..<4096).contains($0) }) ?? true,
                  (entry.catches ?? []).allSatisfy(Self.validCatch) else { throw Failure.invalid }
            byID[entry.id] = entry
        }
        var recipesByID: [String: StardewWikiRecipe] = [:]
        var recipesByProduct: [String: [StardewWikiRecipe]] = [:]
        for recipe in pack.recipes ?? [] {
            guard !recipe.id.isEmpty, recipesByID[recipe.id] == nil, byID[recipe.product] != nil,
                  recipe.amount > 0, !recipe.ingredients.isEmpty, recipe.ingredients.allSatisfy({
                      !$0.label.isEmpty && $0.amount > 0 && ($0.target.map { byID[$0] != nil } ?? true)
                  }) else { throw Failure.invalid }
            recipesByID[recipe.id] = recipe
            recipesByProduct[recipe.product, default: []].append(recipe)
        }
        for entry in pack.entries {
            let links = (entry.sources ?? []) + (entry.uses ?? []) + (entry.quests ?? [])
            guard links.allSatisfy({ !$0.title.isEmpty && ($0.target.map { byID[$0] != nil } ?? true) }),
                  (entry.ingredientIn ?? []).allSatisfy({ recipesByID[$0] != nil }) else { throw Failure.invalid }
        }
        self.gameVersion = pack.gameVersion
        revision = pack.revision
        entries = pack.entries
        self.byID = byID
        self.recipesByID = recipesByID
        self.recipesByProduct = recipesByProduct
        searchTerms = entries.map { entry in
            ([entry.name] + entry.aliases + (entry.catches ?? []).map(\.place)).map(Self.normalize)
        }
    }

    private static func validCatch(_ catchRule: StardewWikiCatch) -> Bool {
        !catchRule.place.isEmpty && catchRule.seasons.allSatisfy { (0..<4).contains($0) } &&
            catchRule.hours.allSatisfy {
                $0.count == 2 && (0..<2600).contains($0[0]) && ($0[0] + 1...2600).contains($0[1]) &&
                    $0[0] % 100 < 60 && $0[1] % 100 < 60
            }
    }

    func entry(_ reference: StardewWikiReference) -> StardewWikiEntry? {
        if let id = reference.id, let entry = byID[id] { return entry }
        let title = Self.normalize(reference.title)
        guard !title.isEmpty else { return nil }
        let matches = entries.filter { Self.normalize($0.name) == title }
        return matches.count == 1 ? matches[0] : nil
    }

    func entry(id: String) -> StardewWikiEntry? { byID[id] }

    func recipes(for entry: StardewWikiEntry) -> [StardewWikiRecipe] {
        recipesByProduct[entry.id] ?? []
    }

    func recipes(using entry: StardewWikiEntry) -> [StardewWikiRecipe] {
        (entry.ingredientIn ?? []).compactMap { recipesByID[$0] }
    }

    func search(_ text: String, category: StardewWikiCategory?) -> [StardewWikiEntry] {
        let query = Self.normalize(text)
        var exact: [StardewWikiEntry] = [], prefix: [StardewWikiEntry] = [], other: [StardewWikiEntry] = []
        for (entry, terms) in zip(entries, searchTerms) where category == nil || category == entry.category {
            if query.isEmpty || terms.contains(query) { exact.append(entry) }
            else if terms.contains(where: { $0.hasPrefix(query) }) { prefix.append(entry) }
            else if terms.contains(where: { $0.contains(query) }) { other.append(entry) }
        }
        return exact + prefix + other
    }

    private static func normalize(_ text: String) -> String {
        text.trimmingCharacters(in: .whitespacesAndNewlines)
            .folding(options: [.caseInsensitive, .widthInsensitive, .diacriticInsensitive], locale: Locale(identifier: "en_US_POSIX"))
    }

}

@MainActor final class StardewWikiStore: ObservableObject {
    let catalog: StardewWikiCatalog?

    init(bundle: Bundle = .main) {
        let version = bundle.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? ""
        let packaged = bundle.url(forResource: "stardew-wiki", withExtension: "json", subdirectory: "dm")
        catalog = packaged.flatMap { try? Self.readPack($0, gameVersion: version) }
    }

    private static func readPack(_ url: URL, gameVersion: String) throws -> StardewWikiCatalog {
        let info = try url.resourceValues(forKeys: [.isRegularFileKey, .fileSizeKey])
        guard info.isRegularFile == true, let size = info.fileSize, size <= StardewWikiCatalog.maxBytes else {
            throw StardewWikiCatalog.Failure.invalid
        }
        let data = try Data(contentsOf: url)
        return try StardewWikiCatalog(data: data, gameVersion: gameVersion)
    }
}
