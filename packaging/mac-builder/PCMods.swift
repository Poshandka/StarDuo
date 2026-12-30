import SwiftUI

struct PCMod: Decodable {
    let id, key, name, version, path, note: String
    let needs: [String]
    let blocked, config: Bool
}

struct ModSelection {
    private(set) var keys = Set<String>()

    mutating func toggle(_ row: PCMod, on: Bool, rows: [PCMod]) {
        guard !row.blocked else { return }
        if on {
            keys.insert(row.key)
            keys.formUnion(row.needs)
        } else {
            keys.remove(row.key)
            for other in rows where other.needs.contains(row.key) { keys.remove(other.key) }
        }
    }

    mutating func includeAll(_ rows: [PCMod]) {
        keys = Set(rows.filter { !$0.blocked }.map(\.key))
    }

    mutating func refresh(_ rows: [PCMod]) -> Int {
        let old = keys
        keys.formIntersection(rows.filter { !$0.blocked }.map(\.key))
        for row in rows where keys.contains(row.key) { keys.formUnion(row.needs) }
        return old.subtracting(keys).count
    }
}

struct PCModPicker: View {
    let rows: [PCMod]
    let problem: String
    @State var draft: ModSelection
    let apply: (ModSelection) -> Void
    let scan: () -> Void
    var saveRoot: URL?
    var choose: (() -> Void)?
    private var saves: Bool { saveRoot != nil }
    @State private var search = ""
    @Environment(\.dismiss) var dismiss

    private var visible: [PCMod] {
        rows.filter { row in
            search.isEmpty || [row.name, row.id, row.path, row.note].contains {
                $0.localizedCaseInsensitiveContains(search)
            }
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text(saves ? "随包带入存档" : "电脑上的 Mod").font(.title3.bold())
                Spacer()
                Text("已选 \(draft.keys.count) / \(rows.count)   ·   需处理 \(rows.filter(\.blocked).count) 项")
                    .foregroundStyle(Farm.caption)
            }
            if let saveRoot {
                HStack {
                    Text(saveRoot.path).lineLimit(1).truncationMode(.middle).help(saveRoot.path)
                    Spacer()
                    Button("更改目录") { dismiss(); DispatchQueue.main.async { choose?() } }
                }
            }
            HStack(spacing: 16) {
                TextField("搜索名称、标识或问题", text: $search).textFieldStyle(.roundedBorder)
                Button("全选可用") { draft.includeAll(rows) }
                Button("清空") { draft = ModSelection() }
                Button("重新扫描") { dismiss(); scan() }
            }
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 0) {
                    if visible.isEmpty {
                        Text(!problem.isEmpty ? problem : rows.isEmpty ?
                             saves ? "未找到过夜存档。请选择包含各角色文件夹的 Saves 目录。" :
                             "未找到已安装的 Mod。把 ZIP 或解压的 Mod 文件夹放进游戏的 Mods 目录，再点重新扫描。" : "没有匹配项。")
                            .padding().fixedSize(horizontal: false, vertical: true)
                    }
                    ForEach(visible, id: \.key) { row in
                        Toggle(isOn: Binding(get: { draft.keys.contains(row.key) },
                                             set: { draft.toggle(row, on: $0, rows: rows) })) {
                            VStack(alignment: .leading, spacing: 4) {
                                HStack {
                                    Text(row.name).font(.system(size: 14, weight: .semibold))
                                    Text(row.version).foregroundStyle(Farm.caption)
                                    Spacer()
                                    if row.config && !saves { Text("含配置").foregroundStyle(Farm.success) }
                                }
                                Text((row.blocked ? "需处理 · " : "") + row.note)
                                    .foregroundStyle(row.blocked ? Farm.error : Farm.caption)
                                    .fixedSize(horizontal: false, vertical: true)
                                Text(row.id + "  ·  " + row.path)
                                    .font(.caption).lineLimit(1).truncationMode(.middle).help(row.path)
                            }.contentShape(Rectangle())
                        }
                        .toggleStyle(.checkbox).disabled(row.blocked).padding(10)
                        Divider()
                    }
                }
            }.frame(height: 326).background(Farm.field)
            Text(saves ? "默认带入全部完整的过夜存档。启动游戏时只导入本机没有的农场，已有进度不会被覆盖。成品含个人数据，请勿分发。"
                 : "自动勾选必需前置。静态检查不能保证运行。配置随新 Mod 导入，已有同 ID 不覆盖。安装后在游戏「Mod 管理」中启用。成品可能含个人配置，请勿公开。")
                .font(.system(size: 13)).fixedSize(horizontal: false, vertical: true)
            HStack {
                Spacer()
                Button("取消") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("确定") { apply(draft); dismiss() }.keyboardShortcut(.defaultAction)
            }
        }.padding(24).frame(width: 642).background(Farm.parchment).foregroundStyle(Farm.ink)
            .overlay(Rectangle().strokeBorder(Farm.line, lineWidth: 4))
            .preferredColorScheme(.light)
    }
}
