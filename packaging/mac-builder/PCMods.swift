import SwiftUI

struct PCMod: Decodable {
    let id, key, name, version, path, note: String
    let needs: [String]
    let frameworks: [String]?
    let blocked, config: Bool
    let skipped, retry, waiting: Bool?
    let review: String?

    var status: String {
        if review != nil || waiting == true { return "待确认" }
        if retry == true { return "缺少前置" }
        return blocked ? "需检查" : ""
    }
}

struct PCIssue: Decodable {
    let kind, title, detail: String
    let nexus: Int
    let review: String?

    var label: String {
        switch kind {
        case "missing": return "缺少前置"
        case "review": return "疑似示例"
        case "bundle": return "已自动拆分"
        case "skip": return "自动跳过"
        default: return "需检查"
        }
    }
}

struct ModSelection {
    private(set) var keys = Set<String>()

    func frameworks(in rows: [PCMod]) -> Set<String> {
        Set(rows.filter { !$0.blocked && keys.contains($0.key) }.flatMap { $0.frameworks ?? [] })
    }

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

    mutating func confirmExamples(_ issue: PCIssue, rows: [PCMod]) {
        guard issue.kind == "review", let review = issue.review,
              rows.contains(where: { $0.blocked && $0.review == review }) else { return }
        keys.insert(review)
    }

    mutating func includeAll(_ rows: [PCMod]) {
        keys = Set(rows.filter { !$0.blocked }.map(\.key))
    }

    mutating func restoreDependencies(previous: [PCMod], rows: [PCMod], deselected: Set<String> = []) {
        let pending = Set(previous.filter { $0.retry == true }.map(\.key))
        let excluded = Set(previous.filter { !$0.blocked }.map(\.key)).subtracting(keys).union(deselected)
        for row in rows where !row.blocked && pending.contains(row.key)
            && !excluded.contains(row.key) && excluded.isDisjoint(with: row.needs) {
            toggle(row, on: true, rows: rows)
        }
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
    let scan: (ModSelection, Bool) -> Void
    var issues: [PCIssue] = []
    @State var assisting = false
    var saveRoot: URL?
    var choose: (() -> Void)?
    private var saves: Bool { saveRoot != nil }
    @State private var search = ""
    @State private var filter = 0
    @State private var expanded: String?
    private var listed: [PCMod] { rows.filter { $0.skipped != true } }
    private var pending: Int { listed.filter(\.blocked).count }
    @Environment(\.dismiss) var dismiss

    private var visible: [PCMod] {
        listed.filter { row in
            if filter == 1 && !draft.keys.contains(row.key) { return false }
            if filter == 2 && !row.blocked { return false }
            return search.isEmpty || [row.name, row.id, row.path, row.note].contains {
                $0.localizedCaseInsensitiveContains(search)
            }
        }
    }

    private var summary: String {
        let selected = "已选 \(draft.keys.count) 个"
        return pending == 0 ? selected : selected + "   ·   需处理 \(pending) 个"
    }

    private var recordsOnly: Bool {
        problem.isEmpty && !issues.isEmpty && issues.allSatisfy {
            $0.kind == "bundle" || $0.kind == "skip"
        }
    }

    private var report: some View {
        LazyVStack(alignment: .leading, spacing: 0) {
            if !issues.contains(where: { $0.kind == "missing" || $0.kind == "error" || $0.kind == "review" }) {
                Text("没有待处理问题，已选 \(draft.keys.count) 项。").foregroundStyle(Farm.success).padding(12)
                Divider()
            }
            ForEach(issues.indices, id: \.self) { index in
                let item = issues[index]
                VStack(alignment: .leading, spacing: 5) {
                    HStack {
                        Text(item.label).font(.callout.bold())
                            .foregroundStyle(item.kind == "error" ? Farm.error :
                                                item.kind == "bundle" ? Farm.success : Farm.caption)
                        Text(item.title).font(.system(size: 14, weight: .semibold))
                        Spacer()
                        if item.kind == "review", item.review != nil {
                            Button("确认跳过示例") {
                                draft.confirmExamples(item, rows: rows)
                                dismiss()
                                scan(draft, true)
                            }.fixedSize()
                        } else if item.nexus > 0,
                           let url = URL(string: "https://www.nexusmods.com/stardewvalley/mods/\(item.nexus)?tab=files") {
                            Link("前往下载 ↗", destination: url).fixedSize()
                        }
                    }
                    Text(item.detail).font(.callout).textSelection(.enabled)
                }.padding(12).fixedSize(horizontal: false, vertical: true)
                Divider()
            }
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text(saves ? "随包带入存档" : assisting ? (recordsOnly ? "处理记录" : "处理结果") : "Mod 管理").font(.title3.bold())
                Spacer()
                Text(summary).foregroundStyle(Farm.caption).lineLimit(1).minimumScaleFactor(0.8)
            }
            if let saveRoot {
                HStack {
                    Text(saveRoot.path).lineLimit(1).truncationMode(.middle).help(saveRoot.path)
                    Spacer()
                    Button("更改目录") { dismiss(); DispatchQueue.main.async { choose?() } }
                }
            }
            HStack(spacing: 12) {
                if assisting {
                    Text("已保留原有勾选，未修改电脑文件。")
                    Spacer()
                } else {
                    TextField("搜索名称、标识或问题", text: $search).textFieldStyle(.roundedBorder)
                    Button("全选可用") { draft.includeAll(rows) }
                    Button("清空") { draft = ModSelection() }
                }
                if !assisting || !recordsOnly {
                    Button(assisting ? "补齐后重扫" : "重新扫描") { dismiss(); scan(draft, assisting) }
                }
            }
            if !saves && !assisting {
                Picker("筛选 Mod", selection: $filter) {
                    Text("全部 \(listed.count)").tag(0)
                    Text("已选择 \(draft.keys.count)").tag(1)
                    Text("需处理 \(pending)").tag(2)
                }.pickerStyle(.segmented).labelsHidden()
            }
            ScrollView {
                if assisting {
                    report
                } else {
                    modList
                }
            }.frame(height: 326).background(Farm.field)
            Text(saves ? "默认带入全部完整的过夜存档。启动游戏时只导入本机没有的农场，已有进度不会被覆盖。成品含个人数据，请勿分发。"
                 : recordsOnly ? "已自动处理，无需逐项确认。原文件保持不变，按当前勾选打包。代码 Mod 仍需在游戏中验证。"
                 : assisting && issues.contains(where: { $0.kind == "review" }) ? "逐项核对疑似示例。确认后会重新扫描并勾选主包及所需前置。未经确认的主包不会带入。"
                 : assisting ? "重扫会勾选补齐后可用的项目和所需前置。也可只带入已选项。若存档依赖缺失的 Mod，请补齐后再读档。"
                 : "自动勾选必需前置。已有配置不覆盖。请在游戏「Mod 管理」中启用并验证。")
                .font(.system(size: 13)).fixedSize(horizontal: false, vertical: true)
            HStack {
                if !saves && !issues.isEmpty {
                    Button(assisting ? "返回列表" : recordsOnly ? "处理记录" : "一键处理") {
                        if assisting || recordsOnly { assisting.toggle() }
                        else { dismiss(); scan(draft, true) }
                    }.disabled(!problem.isEmpty)
                }
                Spacer()
                Button("取消") { dismiss() }.keyboardShortcut(.cancelAction)
                Button(assisting && !recordsOnly ? "仅带入已选的 \(draft.keys.count) 项" : "确定") {
                    apply(draft); dismiss()
                }.keyboardShortcut(.defaultAction).disabled(!problem.isEmpty)
            }
        }.padding(24).frame(width: 642).background(Farm.parchment).foregroundStyle(Farm.ink)
            .overlay(Rectangle().strokeBorder(Farm.line, lineWidth: 4))
            .preferredColorScheme(.light)
    }

    private var modList: some View {
        LazyVStack(alignment: .leading, spacing: 0) {
            if visible.isEmpty {
                Text(!problem.isEmpty ? problem : listed.isEmpty ?
                     saves ? "未找到过夜存档。请选择包含各角色文件夹的 Saves 目录。" :
                     "未找到已安装的 Mod。把 ZIP 或解压的 Mod 文件夹放进游戏的 Mods 目录，再点重新扫描。" : filter == 2 && pending == 0 ? "没有需要处理的 Mod。" : "没有匹配项。")
                    .padding().fixedSize(horizontal: false, vertical: true)
            }
            ForEach(visible, id: \.key) { row in
                HStack(spacing: 8) {
                    Toggle(row.name, isOn: Binding(get: { draft.keys.contains(row.key) },
                                                   set: { draft.toggle(row, on: $0, rows: rows) }))
                        .toggleStyle(.checkbox).labelsHidden().disabled(row.blocked)
                    Button {
                        expanded = expanded == row.key ? nil : row.key
                    } label: {
                        HStack(spacing: 12) {
                            Text(row.name).font(.system(size: 14, weight: .semibold))
                                .lineLimit(1).truncationMode(.tail)
                            Spacer(minLength: 4)
                            if row.blocked {
                                Text(row.status).foregroundStyle(row.retry == true ? Farm.caption : Farm.error)
                            }
                            Text(row.version).foregroundStyle(Farm.caption).lineLimit(1)
                            Image(systemName: expanded == row.key ? "chevron.up" : "chevron.down")
                                .font(.caption.bold()).foregroundStyle(Farm.caption)
                        }.frame(height: 36).contentShape(Rectangle())
                    }.buttonStyle(.plain).help("查看详情 · " + row.name)
                }.padding(.horizontal, 12)
                if saves || expanded == row.key {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(row.note + (row.config && !saves ? " · 含配置" : ""))
                            .foregroundStyle(row.blocked ? Farm.error : Farm.caption)
                        Text(row.id + "  ·  " + row.path).font(.caption)
                        if let keys = row.frameworks, !keys.isEmpty {
                            Text("自动匹配 · " + keys.compactMap { FrameworkChoice(rawValue: $0)?.title }.joined(separator: "、"))
                        }
                    }.frame(maxWidth: .infinity, alignment: .leading).textSelection(.enabled)
                        .fixedSize(horizontal: false, vertical: true).padding(.leading, 36)
                        .padding(.trailing, 10).padding(.bottom, 10)
                }
                Divider()
            }
        }
    }
}
