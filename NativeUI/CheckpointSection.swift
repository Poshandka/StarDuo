import SwiftUI

enum SaveCenterLaunch {
    case steam
    case checkpoint(String)
}

struct CheckpointInfo: Identifiable, Decodable, Sendable {
    let id, slot, farm: String
    let latest: Bool
    let savedAt: Int64
    let location, season: String
    let year, day, time: Int

    static func savedTime(_ seconds: Int64) -> String {
        guard seconds > 0 else { return "" }
        let date = Date(timeIntervalSince1970: TimeInterval(seconds))
        let calendar = Calendar.autoupdatingCurrent
        let clock = String(format: "%02d:%02d", calendar.component(.hour, from: date), calendar.component(.minute, from: date))
        if calendar.isDateInToday(date) { return "今天 " + clock }
        if calendar.isDateInYesterday(date) { return "昨天 " + clock }
        let format = Date.FormatStyle(date: .numeric, time: .omitted, locale: stardewSettingsLocale)
        return date.formatted(format) + " " + clock
    }

    static func place(_ name: String) -> String {
        if name.hasPrefix("UndergroundMine") {
            if let level = Int(name.dropFirst("UndergroundMine".count)), (1...120).contains(level) {
                return "矿洞 \(level) 层"
            }
            return "矿洞"
        }
        return ["Farm": "农场", "FarmHouse": "农舍", "FarmCave": "农场山洞", "Greenhouse": "温室",
                "Town": "小镇", "Mine": "矿洞", "Beach": "海滩", "Forest": "森林", "Mountain": "山区",
                "BusStop": "巴士站", "Backwoods": "偏远森林", "Tunnel": "隧道", "Desert": "沙漠",
                "Saloon": "星之果实餐吧", "SeedShop": "皮埃尔的杂货店", "CommunityCenter": "社区中心",
                "IslandWest": "姜岛西部", "IslandSouth": "姜岛南部", "IslandFarmHouse": "姜岛农舍",
                "Railroad": "铁路", "Sewer": "下水道", "Woods": "秘密森林"][name] ?? name
    }

    var headline: String {
        [Self.savedTime(savedAt), Self.place(location)].filter { !$0.isEmpty }.joined(separator: " · ")
    }

    var gameTime: String {
        let period = ["spring": "春", "summer": "夏", "fall": "秋", "winter": "冬"][season.lowercased()] ?? season
        let clock = String(format: "%02d:%02d", time / 100, time % 100)
        return "第 \(year) 年 · \(period) \(day) 日 · \(clock)"
    }

    var artwork: String { Self.artwork(for: location) }

    static func artwork(for location: String) -> String {
        switch location {
        case "Farm", "FarmHouse", "Greenhouse", "IslandFarmHouse": return "CheckpointFarm"
        case "Mine", "FarmCave", "SkullCave": return "CheckpointMine"
        case "Town", "Saloon", "SeedShop", "CommunityCenter": return "CheckpointTown"
        default: return location.hasPrefix("UndergroundMine") ? "CheckpointMine" : "CheckpointValley"
        }
    }

    static func load() async -> [Self]? {
        await Task.detached(priority: .userInitiated) {
            guard let text = starduo_launcher_history() else { return nil as [Self]? }
            return try? JSONDecoder().decode([Self].self, from: Data(text.utf8))
        }.value
    }
}

struct CheckpointSection: View {
    @ObservedObject var model: CloudSaveModel
    let launch: (SaveCenterLaunch) -> Void
    @State private var entries: [CheckpointInfo] = []
    @State private var slot: String?
    @State private var pending: CheckpointInfo?
    @State private var loading = true
    @State private var failed = false
    @Environment(\.dynamicTypeSize) private var textSize

    private var locked: Bool {
        model.busy || model.waitingForPlay || model.farmPicker != nil ||
        model.center["playing"] as? Bool == true || sd_cloud_active() != 0
    }

    var body: some View {
        let farms = entries.reduce(into: [CheckpointInfo]()) { result, item in
            if !result.contains(where: { $0.slot == item.slot }) { result.append(item) }
        }
        let visible = entries.filter { $0.slot == (slot ?? farms.first?.slot) }
        Section {
            if loading {
                ProgressView("正在核对即时存档…").font(.subheadline)
            } else if failed {
                Button("重新读取即时存档") { loading = true }
            } else {
                ForEach(visible) { item in
                    row(item, first: item.id == visible.first?.id)
                }
            }
        } header: {
            if loading || failed || !farms.isEmpty {
                HStack {
                    Text("即时存档").fixedSize()
                    Spacer(minLength: 8)
                    if let current = visible.first {
                        if farms.count > 1 {
                            Menu {
                                Picker("选择农场", selection: $slot) {
                                    ForEach(farms) { farm in
                                        Text(label(farm, among: farms)).tag(Optional(farm.slot))
                                    }
                                }
                            } label: {
                                HStack(spacing: 5) {
                                    Text(label(current, among: farms)).lineLimit(1).truncationMode(.middle)
                                    Image(systemName: "chevron.up.chevron.down").imageScale(.small)
                                }
                                .foregroundStyle(.tint)
                                .frame(minHeight: 44).contentShape(Rectangle())
                            }
                            .accessibilityIdentifier("save-center.farm")
                        } else {
                            Text(current.farm).lineLimit(1)
                        }
                    }
                }.textCase(nil)
            }
        } footer: {
            if !entries.isEmpty { Text("每个农场保留最近 3 份即时存档。") }
        }
        .task(id: loading) {
            guard loading else { return }
            let list = await CheckpointInfo.load()
            guard !Task.isCancelled else { return }
            entries = list ?? []
            slot = entries.first?.slot
            failed = list == nil
            loading = false
        }
        .alert("恢复这份进度？", isPresented: Binding(get: { pending != nil }, set: { if !$0 { pending = nil } }),
               presenting: pending) { item in
            Button("取消", role: .cancel) {}
            Button("恢复") {
                guard !locked else { return }
                launch(.checkpoint(item.id))
            }.accessibilityIdentifier("save-center.confirm-restore")
        } message: { item in
            Text("\(label(item, among: farms))\n\(item.headline)\n\(item.gameTime)")
        }
    }

    // Farm names and even player names can coincide. Keep selection keyed by slot.
    private func label(_ item: CheckpointInfo, among farms: [CheckpointInfo]) -> String {
        guard farms.contains(where: { $0.slot != item.slot && $0.farm == item.farm }) else { return item.farm }
        return item.farm + " · " + item.slot
    }

    private func row(_ item: CheckpointInfo, first: Bool) -> some View {
        let layout = textSize.isAccessibilitySize
            ? AnyLayout(VStackLayout(alignment: .leading, spacing: 6))
            : AnyLayout(HStackLayout(spacing: 10))
        return layout {
            HStack(spacing: 11) {
                // Both hosts bundle loose PNGs, without an asset catalog.
                if let art = UIImage(named: item.artwork) {
                    Image(uiImage: art).renderingMode(.original).resizable().interpolation(.none)
                        .frame(width: 44, height: 44)
                        .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                        .accessibilityHidden(true)
                }
                VStack(alignment: .leading, spacing: 5) {
                    Text(item.headline).font(.body.weight(.medium))
                    Text(item.gameTime).font(.footnote).foregroundStyle(.secondary)
                }
                .monospacedDigit().fixedSize(horizontal: false, vertical: true)
                .frame(maxWidth: .infinity, alignment: .leading)
                .accessibilityElement(children: .combine)
            }
            if item.latest {
                HStack(spacing: 4) {
                    Image(systemName: "checkmark.circle.fill").accessibilityHidden(true)
                    Text("最新")
                }
                .font(.footnote.weight(.medium)).foregroundStyle(.green)
                .fixedSize().frame(minWidth: 54).accessibilityIdentifier("save-center.latest")
            } else {
                Button { pending = item } label: {
                    Text(first ? "继续" : "恢复").font(.subheadline.weight(.medium))
                        .padding(.horizontal, 12).padding(.vertical, 7)
                        .background(.tint.opacity(0.13), in: Capsule())
                        .frame(minWidth: 44, minHeight: 44).contentShape(Rectangle())
                }
                .buttonStyle(.borderless).fixedSize().disabled(locked)
                .accessibilityLabel("恢复 \(item.headline)，\(item.gameTime)")
                .accessibilityIdentifier("save-center.restore." + item.id)
            }
        }
        .listRowInsets(EdgeInsets(top: 12, leading: 16, bottom: 12, trailing: 16))
    }
}
