import SwiftUI

struct PCMod: Decodable {
    let id, key, name, version, path, note: String
    let needs: [String]
    let examples: [String]?
    let blocked, config: Bool
    let skipped, retry, waiting: Bool?
    let review: String?

    var status: String {
        if review != nil || waiting == true { return "待确认 · " }
        if skipped == true { return "自动跳过 · " }
        if retry == true { return "待补前置 · " }
        return blocked ? "需处理 · " : ""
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
        case "example": return "已排除示例"
        case "bundle": return "已自动拆分"
        case "skip": return "自动跳过"
        default: return "需检查"
        }
    }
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

    mutating func confirmExamples(_ issue: PCIssue, rows: [PCMod]) {
        guard issue.kind == "review", let review = issue.review,
              rows.contains(where: { $0.blocked && $0.review == review }) else { return }
        keys.insert(review)
    }

    mutating func includeAll(_ rows: [PCMod]) {
        keys = Set(rows.filter { !$0.blocked }.map(\.key))
    }

    mutating func restoreDependencies(previous: [PCMod], rows: [PCMod]) {
        let pending = Set(previous.filter { $0.retry == true }.map(\.key))
        let excluded = Set(previous.filter { !$0.blocked }.map(\.key)).subtracting(keys)
        for row in rows where !row.blocked && pending.contains(row.key) && excluded.isDisjoint(with: row.needs) {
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
    @Environment(\.dismiss) var dismiss

    private var visible: [PCMod] {
        rows.filter { row in
            search.isEmpty || [row.name, row.id, row.path, row.note].contains {
                $0.localizedCaseInsensitiveContains(search)
            }
        }
    }

    private var summary: String {
        let selected = "已选 \(draft.keys.count) / \(rows.count)"
        if saves { return selected + "   ·   需处理 \(rows.filter(\.blocked).count) 项" }
        let examples = rows.filter { !$0.blocked }.reduce(0) { $0 + ($1.examples?.count ?? 0) }
        let counts = [
            ("待确认", issues.filter { $0.kind == "review" }.count),
            ("缺前置", issues.filter { $0.kind == "missing" }.count),
            ("需检查", issues.filter { $0.kind == "error" }.count),
            ("跳过整包", rows.filter { $0.skipped == true }.count),
            ("已排除示例", examples)
        ]
        return selected + counts.filter { $0.1 > 0 }.map { "   ·   \($0.0) \($0.1)" }.joined()
    }

    private var recordsOnly: Bool {
        problem.isEmpty && !issues.isEmpty && issues.allSatisfy {
            $0.kind == "example" || $0.kind == "bundle" || $0.kind == "skip"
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
                                                (item.kind == "example" || item.kind == "bundle") ? Farm.success : Farm.caption)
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
                Text(saves ? "随包带入存档" : assisting ? (recordsOnly ? "处理记录" : "处理结果") : "电脑上的 Mod").font(.title3.bold())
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
                 : "自动勾选必需前置。静态检查不能保证运行。配置随新 Mod 导入，已有同 ID 不覆盖。安装后在游戏「Mod 管理」中启用。成品可能含个人配置，请勿公开。")
                .font(.system(size: 13)).fixedSize(horizontal: false, vertical: true)
            HStack {
                if !saves {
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
                        Text(row.status + row.note)
                            .foregroundStyle(row.blocked && row.skipped != true && row.retry != true ? Farm.error : Farm.caption)
                            .fixedSize(horizontal: false, vertical: true)
                        Text(row.id + "  ·  " + row.path)
                            .font(.caption).lineLimit(1).truncationMode(.middle).help(row.path)
                    }.contentShape(Rectangle())
                }
                .toggleStyle(.checkbox).disabled(row.blocked).padding(10)
                Divider()
            }
        }
    }
}
