// Compiled in the generated companion file to reuse its original game artwork.
private enum SVModListFilter: String, CaseIterable {
    case all = "全部", selected = "已勾选", disabled = "已停用", issues = "有问题"

    func includes(selected: Bool, issue: Bool) -> Bool {
        switch self {
        case .all: true
        case .selected: selected
        case .disabled: !selected
        case .issues: selected && issue
        }
    }

    static func matches(_ words: [String], name: String, original: String, id: String) -> Bool {
        words.allSatisfy { word in
            name.localizedCaseInsensitiveContains(word) || original.localizedCaseInsensitiveContains(word)
                || id.localizedCaseInsensitiveContains(word)
        }
    }
}

private struct SVModLibraryPage: View {
    private struct Item: Identifiable { let id: Int; let index: Int }
    @ObservedObject var model: StardewDuoModel
    let surface: Int
    let close: () -> Void
    @State private var detail: Int?
    @State private var filter = SVModListFilter.all
    @State private var search = ""
    @FocusState private var editingSearch: Bool
    @State private var batchOpen = false
    @State private var recoveryOpen = false
    @State private var errorDetail: String?
    @State private var reportToken: Int?
    @State private var settingsID: String?
    @State private var checkedPairedSelection = false
    private var busy: Bool { model.number("modlib.busy") != 0 }
    private var count: Int { max(0, model.number("modlib.count")) }
    private var hasCatalog: Bool { model.values["stardew.modlib.count"] != nil }
    private var supportsBatch: Bool { model.number("modlib.batch") != 0 }
    private var detailNeedingInformation: Int? {
        guard let detail,
              let index = (0..<count).first(where: { model.number(key($0) + ".token") == detail }),
              model.values["stardew." + key(index) + ".description"] == nil else { return nil }
        return detail
    }
    private var visibleItems: [Item] {
        let words = search.split(whereSeparator: { $0.isWhitespace }).map(String.init)
        return (0..<count).compactMap { index in
            let prefix = key(index)
            if filter != .all {
                let selected = model.number(prefix + ".enabled") != 0
                // Older paired hosts only publish the runtime error flag.
                let issue = model.number(prefix + ".attention") != 0 || model.number(prefix + ".error") != 0
                guard filter.includes(selected: selected, issue: issue) else { return nil }
            }
            if !words.isEmpty && !SVModListFilter.matches(words, name: model.text(prefix + ".name"),
                original: model.text(prefix + ".original"), id: model.text(prefix + ".id")) { return nil }
            return Item(id: model.number(prefix + ".token"), index: index)
        }
    }
    private func key(_ index: Int) -> String { "modlib.\(index)" }
    private func text(_ value: String, _ height: CGFloat = 20, width: CGFloat? = nil) -> some View {
        SVText(model: model, value: value, height: height, fitWidth: width)
    }

    var body: some View {
        GeometryReader { geometry in
            if let settingsID {
                SVModSettingsPage(model: model, expectedID: settingsID) { self.settingsID = nil }
            } else if recoveryOpen {
                recoveryPage
            } else if let reportToken, let index = (0..<count).first(where: { model.number(key($0) + ".token") == reportToken }) {
                reportPage(index)
            } else {
                library(width: geometry.size.width)
            }
        }.background(SVBox(model: model, edge: 12, dialoguePaper: true))
            .alert("模组管理详情", isPresented: Binding(get: { errorDetail != nil }, set: { if !$0 { errorDetail = nil } })) {
                Button("好", role: .cancel) {}
            } message: { Text(errorDetail ?? "") }
            .onAppear { model.action("mod.open", surface) }
            .onDisappear { if supportsBatch { model.action("mod.close", surface) } }
            .onChange(of: hasCatalog) { _, available in
                if supportsBatch && !available { model.action("mod.open", surface) }
            }
            .onChange(of: detailNeedingInformation, initial: true) { _, token in
                if let token {
                    if model.number("modlib.detailOnDemand") != 0 { model.action("mod.detail", token) }
                    else { model.action("mod.info") }
                }
            }
            .task(id: count) {
                if let id = pcRemoteTestEnvironment["STARDUO_UI_TEST_MOD_DETAIL"],
                   let index = (0..<count).first(where: { model.text(key($0) + ".id") == id }) {
                    detail = model.number(key(index) + ".token")
                }
            }
    }

    private func library(width: CGFloat) -> some View {
        let items = visibleItems
        return VStack(alignment: .leading, spacing: 5) {
            HStack {
                text("Mod 管理", 23)
                Spacer(minLength: 4)
                SVWorkbenchButton(model: model, title: "恢复", height: 34) { recoveryOpen = true }
                    .frame(width: 58).accessibilityIdentifier("StarDuoModRecovery")
                SVWorkbenchButton(model: model, title: "返回", height: 34, action: close)
                    .frame(width: 66).accessibilityIdentifier("StarDuoModLibraryDone")
            }
            HStack(spacing: 5) {
                HStack(spacing: 4) {
                    Image(systemName: "magnifyingglass").accessibilityHidden(true)
                    TextField("名称、ID 或 #尾号", text: $search)
                        .textInputAutocapitalization(.never).autocorrectionDisabled()
                        .focused($editingSearch).submitLabel(.done).onSubmit { editingSearch = false }
                        .accessibilityIdentifier("StarDuoModSearch")
                    if !search.isEmpty {
                        Button { search = "" } label: { Image(systemName: "xmark.circle.fill") }
                            .buttonStyle(.plain).accessibilityLabel("清除搜索")
                    }
                }.font(.system(size: 15)).padding(.horizontal, 8).frame(minHeight: 34)
                    .background(SVBox(model: model, edge: 4, fill: svCream))
                Menu {
                    ForEach(SVModListFilter.allCases, id: \.self) { choice in
                        Button {
                            filter = choice
                            editingSearch = false
                        } label: {
                            if filter == choice { Label(choice.rawValue, systemImage: "checkmark") }
                            else { Text(choice.rawValue) }
                        }
                    }
                } label: {
                    HStack(spacing: 3) {
                        text(filter.rawValue, 17)
                        Image(systemName: "chevron.down").font(.system(size: 10, weight: .bold))
                    }.padding(.horizontal, 7).frame(minHeight: 34)
                        .background(SVBox(model: model, edge: 4, fill: svHoney))
                }.foregroundStyle(svInk).accessibilityLabel("筛选，" + filter.rawValue)
                    .accessibilityIdentifier("StarDuoModFilters")
            }
            ScrollView(.vertical) {
                LazyVStack(spacing: 4) {
                    if count == 0 { text(busy || !hasCatalog ? "正在读取 Mod…" : "尚未导入 Mod", 20).padding(.vertical, 24) }
                    else if items.isEmpty {
                        text(filter == .issues && search.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                            ? "已勾选的 Mod 中没有发现问题" : "没有匹配的 Mod", 17, width: max(1, width - 28))
                            .padding(.vertical, 16)
                    }
                    ForEach(items) { item in
                        row(item.index, width: max(1, width - 28))
                    }
                }.padding(2)
            }.scrollBounceBehavior(.basedOnSize)
                .accessibilityIdentifier("StarDuoModLibrary")
            if !editingSearch {
                if supportsBatch && batchOpen { batchOptions(items) }
                if model.number("modlib.error") != 0 {
                    Button { errorDetail = model.text("modlib.message") } label: {
                        HStack {
                            Text(model.text("modlib.message")).lineLimit(3).fixedSize(horizontal: false, vertical: true)
                            Image(systemName: "info.circle")
                        }.font(.system(size: 12, weight: .medium)).foregroundStyle(svRed)
                    }
                    .buttonStyle(.plain).accessibilityHint("查看完整原因")
                    .accessibilityIdentifier("StarDuoModLibraryError")
                } else {
                    text(model.text("modlib.message"), 15, width: max(1, width - 28))
                        .accessibilityIdentifier("StarDuoModLibraryMessage")
                }
                HStack(spacing: 6) {
                    VStack(alignment: .leading, spacing: 1) {
                        text(supportsBatch
                             ? "已勾选 \(model.number("modlib.selected")) / \(model.number("modlib.selectable"))"
                             : "显示 \(items.count) / \(count)", 16)
                        text(model.number("modlib.startDisabled") != 0 ? "原版模式" : model.number("modlib.safeMode") != 0
                             ? "恢复模式" : "已加载 \(model.number("modlib.loaded")) · 内容包 \(model.number("modlib.packs"))", 15)
                    }
                    Spacer(minLength: 0)
                    if supportsBatch {
                        Button { batchOpen.toggle() } label: {
                            HStack(spacing: 3) {
                                text("批量", 17)
                                Image(systemName: batchOpen ? "chevron.up" : "chevron.down")
                                    .font(.system(size: 10, weight: .bold))
                            }.padding(.horizontal, 8).frame(height: 39)
                                .background(SVBox(model: model, edge: 4, fill: svHoney))
                        }.buttonStyle(SVPressFeedback())
                            .foregroundStyle(svInk)
                            .disabled(busy || model.number("modlib.selectable") == 0)
                            .accessibilityLabel("批量操作").accessibilityIdentifier("StarDuoModBatch")
                    }
                    SVWorkbenchButton(model: model, title: busy ? "处理中" : "导入 Mod", height: 39) {
                        model.action("mod.import")
                    }.frame(width: 105).disabled(busy)
                        .accessibilityIdentifier("StarDuoModImport")
                }
            }
        }.padding(12)
    }

    private func batchOptions(_ items: [Item]) -> some View {
        let selected = model.number("modlib.selected")
        let selectable = model.number("modlib.selectable")
        let matches = items.filter { model.number(key($0.index) + ".deleted") == 0 }
        let filtered = filter != .all || !search.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        return VStack(spacing: 4) {
            HStack(spacing: 4) {
                batchAction("全选", command: "mod.bulk.enable.all", enabled: selected < selectable)
                batchAction("取消全选", command: "mod.bulk.disable.all", enabled: selected > 0)
            }
            if filtered {
                let tokens = matches.map { String($0.id) }.joined(separator: ",")
                HStack(spacing: 4) {
                    batchAction("全选当前结果", command: "mod.bulk.enable/" + tokens,
                                enabled: matches.contains { model.number(key($0.index) + ".enabled") == 0 })
                    batchAction("停用当前结果", command: "mod.bulk.disable/" + tokens,
                                enabled: matches.contains { model.number(key($0.index) + ".enabled") != 0 })
                }
            }
        }.disabled(busy)
    }

    private func batchAction(_ title: String, command: String, enabled: Bool) -> some View {
        SVWorkbenchButton(model: model, title: title, height: 34) {
            batchOpen = false
            model.action(command)
        }.disabled(!enabled)
    }

    private func row(_ index: Int, width: CGFloat) -> some View {
        let prefix = key(index)
        let id = model.text(prefix + ".id")
        let enabled = model.number(prefix + ".enabled") != 0
        let deleted = model.number(prefix + ".deleted") != 0
        let token = model.number(prefix + ".token")
        let toggleSelection = {
            model.action(enabled ? "mod.disable" : "mod.enable", token)
        }
        return VStack(alignment: .leading, spacing: 5) {
            HStack(spacing: 5) {
                Button(action: toggleSelection) {
                    ZStack {
                        SVBox(model: model, edge: 4, fill: enabled ? svHoney : svCream)
                            .frame(width: 27, height: 27)
                        if enabled {
                            Path { path in
                                path.move(to: CGPoint(x: 10, y: 22))
                                path.addLine(to: CGPoint(x: 17, y: 29))
                                path.addLine(to: CGPoint(x: 32, y: 13))
                            }.stroke(svInk, style: StrokeStyle(lineWidth: 3, lineCap: .square, lineJoin: .miter))
                        }
                    }.frame(width: 42, height: 42).contentShape(Rectangle())
                }.buttonStyle(SVPressFeedback()).disabled(busy || deleted)
                    .accessibilityLabel(model.text(prefix + ".name") + " 启用")
                    .accessibilityValue(enabled ? "1" : "0")
                    .accessibilityIdentifier("StarDuoModToggle." + id)
                    .task(id: detail) {
                        // Paired hardware checks use the visible button's action and a
                        // disposable library that identifies itself in the host snapshot.
                        guard detail == token, !checkedPairedSelection,
                              pcRemoteTestEnvironment["STARDUO_UI_TEST_MOD_DETAIL"] == id,
                              let requested = pcRemoteTestEnvironment["STARDUO_UI_TEST_MOD_SELECTION"],
                              ["on", "off"].contains(requested),
                              (0..<count).contains(where: { model.text(key($0) + ".id") == "StarDuo.PortraitVerification" })
                        else { return }
                        try? await Task.sleep(nanoseconds: 700_000_000)
                        guard !Task.isCancelled, !checkedPairedSelection, !busy, !deleted,
                              model.text(prefix + ".id") == id, model.number(prefix + ".token") == token else { return }
                        checkedPairedSelection = true
                        if (model.number(prefix + ".enabled") != 0) != (requested == "on") { toggleSelection() }
                    }
                Button { editingSearch = false; detail = detail == token ? nil : token } label: {
                    HStack(spacing: 6) {
                        let nameWidth = max(1, width - 123)
                        VStack(alignment: .leading, spacing: 2) {
                            HStack(spacing: 3) {
                                let issue = enabled && (model.number(prefix + ".attention") != 0 || model.number(prefix + ".error") != 0)
                                if issue {
                                    Image(systemName: "exclamationmark.circle.fill").font(.system(size: 14))
                                        .foregroundStyle(svRed).accessibilityLabel("有问题")
                                }
                                text(model.text(prefix + ".name"), 22, width: max(1, nameWidth - (issue ? 17 : 0)))
                            }
                            let status = deleted || model.number(prefix + ".pending") != 0 ? model.text(prefix + ".status")
                                : enabled ? model.text(prefix + ".runtimeLabel") : "已停用"
                            text(status, 15, width: nameWidth)
                        }
                        Spacer(minLength: 0)
                        HStack(spacing: 3) {
                            Text(detail == token ? "收起" : "详情").font(.system(size: 13, weight: .medium))
                            Image(systemName: detail == token ? "chevron.up" : "chevron.down")
                                .font(.system(size: 10, weight: .semibold))
                        }
                        .foregroundStyle(svInk)
                        .accessibilityHidden(true)
                    }.frame(maxWidth: .infinity, minHeight: 42, alignment: .leading)
                        .contentShape(Rectangle())
                }.buttonStyle(.plain).accessibilityLabel(model.text(prefix + ".name") + " 详情")
                    .accessibilityValue(detail == token ? "已展开" : "已收起")
                    .accessibilityIdentifier("StarDuoModDetails." + id)
            }
            let description = model.text(prefix + ".description")
            if detail == token {
                let art = model.text(prefix + ".preview")
                VStack(alignment: .leading, spacing: 7) {
                    Text(verbatim: "v" + model.text(prefix + ".version")).font(.system(size: 12))
                        .foregroundStyle(.secondary)
                    let waiting = model.values["stardew." + prefix + ".description"] == nil
                    Text(verbatim: waiting ? "正在读取简介…" : description.isEmpty ? "作者未提供功能简介" : description)
                        .font(.system(size: 16))
                        .fixedSize(horizontal: false, vertical: true)
                        .accessibilityIdentifier("StarDuoModDescription")
                    let perspective = model.text(prefix + ".perspective")
                    if id.lowercased() == "phuicmt.sdvradiance" {
                        let tunerState = model.number("mods.radiance")
                        SVWorkbenchButton(model: model, title: "打开 SDV 调色盘", height: 40) {
                            model.action("mod.radiance", token)
                        }.disabled(busy || deleted || tunerState != 2)
                            .accessibilityIdentifier("stardew.mods.radiance")
                        let hint = switch tunerState {
                        case 3: "调色盘已在游戏主屏打开。"
                        case 2: "在游戏主屏调整颜色和预设。"
                        case 1: "回到可自由走动的游戏画面后可打开。"
                        default: "进入农场并加载支持调色盘的 SDV-Radiance 后可打开。"
                        }
                        Text(hint)
                            .font(.system(size: 13)).foregroundStyle(.secondary)
                    }
                    if !perspective.isEmpty {
                        let selection = Binding(get: { perspective == "on" }, set: { enabled in
                            model.action(enabled ? "mod.perspective.on" : "mod.perspective.off", token)
                        })
                        HStack(spacing: 0) {
                            Button { selection.wrappedValue.toggle() } label: {
                                text("三维透视", 20)
                                    .frame(maxWidth: .infinity, minHeight: 44, alignment: .leading)
                                    .contentShape(Rectangle())
                            }.buttonStyle(.plain).accessibilityHidden(true)
                            Toggle("三维透视", isOn: selection)
                                .labelsHidden().toggleStyle(.switch).tint(svWood).fixedSize()
                                .accessibilityIdentifier("StarDuoShaderPerspective")
                        }.disabled(busy || deleted || perspective == "unavailable")
                        Text(verbatim: model.text(prefix + ".perspectiveHint"))
                            .font(.system(size: 13)).foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    if !art.isEmpty {
                        Group {
                            if let image = model.images[art] {
                                if image.width > 1 {
                                    let caption = model.text(prefix + ".caption")
                                    Image(image, scale: 1, label: Text(verbatim: caption)).resizable()
                                        .interpolation(.none).scaledToFit()
                                        .frame(maxWidth: .infinity, maxHeight: 208)
                                        .accessibilityIdentifier("StarDuoModPreview")
                                    Text(verbatim: caption).font(.system(size: 12)).foregroundStyle(.secondary)
                                }
                            } else { ProgressView().frame(maxWidth: .infinity, minHeight: 64) }
                        }.task(id: art) { model.requestImage(art) }
                    }
                }.frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 6)
            }
            let warning = model.text(prefix + ".warning")
            if !warning.isEmpty {
                Text(verbatim: warning).font(.system(size: 13, weight: .medium)).foregroundStyle(svRed)
                    .lineLimit(detail == token ? nil : 1).padding(.leading, 6)
            }
            if detail == token {
                text(model.text(prefix + ".runtimeLabel"), 17, width: max(1, width - 24))
                    .accessibilityIdentifier("StarDuoModRuntime." + id)
                if model.number(prefix + ".pending") != 0 {
                    text(model.text(prefix + ".status"), 16, width: max(1, width - 18)).padding(.leading, 6)
                }
                Text(model.text(prefix + ".reason")).font(.system(size: 14, weight: .medium))
                    .fixedSize(horizontal: false, vertical: true).padding(.horizontal, 6)
                let dependencies = model.text(prefix + ".dependencyReport")
                if !dependencies.isEmpty {
                    Text(dependencies).font(.system(size: 13, design: .monospaced))
                        .fixedSize(horizontal: false, vertical: true).padding(.horizontal, 6)
                }
                HStack {
                    if model.number(prefix + ".settings") != 0 {
                        SVWorkbenchButton(model: model, title: "设置", height: 34) {
                            model.action("mod.settings", token); settingsID = id
                        }.frame(width: 64).accessibilityIdentifier("StarDuoModSettings." + id)
                    }
                    SVWorkbenchButton(model: model, title: "具体原因", height: 34) { reportToken = token }
                        .frame(width: 94).accessibilityIdentifier("StarDuoModReport." + id)
                    Spacer(minLength: 0)
                    SVWorkbenchButton(model: model, title: deleted ? "撤销删除" : "删除", height: 34) {
                        model.action(deleted ? "mod.undo" : "mod.remove", token)
                    }.frame(width: 94).disabled(busy)
                        .accessibilityIdentifier("StarDuoModRemove." + id)
                }
            }
        }.padding(7)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(SVBox(model: model, edge: 6, fill: deleted ? svQuiet : svCream))
            .transaction { $0.animation = nil }
    }

    private func reportPage(_ index: Int) -> some View {
        let prefix = key(index)
        return VStack(alignment: .leading, spacing: 10) {
            HStack {
                text("加载诊断", 26)
                Spacer(minLength: 2)
                SVWorkbenchButton(model: model, title: "返回列表", height: 34) { reportToken = nil }
                    .frame(width: 94).accessibilityIdentifier("StarDuoModReportBack")
            }
            ScrollView(.vertical) {
                VStack(alignment: .leading, spacing: 12) {
                    text(model.text(prefix + ".name"), 23)
                    text(model.text(prefix + ".runtimeLabel"), 20)
                    Text(model.text(prefix + ".reason")).font(.system(size: 16, weight: .medium))
                    Text(model.text(prefix + ".details")).font(.system(size: 14, design: .monospaced))
                        .accessibilityIdentifier("StarDuoModFailureDetails")
                    let dependencies = model.text(prefix + ".dependencyReport")
                    if !dependencies.isEmpty {
                        text("所需依赖", 20)
                        Text(dependencies).font(.system(size: 14, design: .monospaced))
                    }
                    Text(model.text(prefix + ".id") + "\nv" + model.text(prefix + ".version"))
                        .font(.system(size: 12, design: .monospaced))
                }.fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: .infinity, alignment: .leading).padding(5)
            }.scrollBounceBehavior(.basedOnSize)
        }.padding(12)
    }

    private var recoveryPage: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                text("启动恢复", 26)
                Spacer(minLength: 2)
                SVWorkbenchButton(model: model, title: "返回列表", height: 34) { recoveryOpen = false }
                    .frame(width: 94).accessibilityIdentifier("StarDuoModRecoveryBack")
            }
            ScrollView(.vertical) {
                VStack(alignment: .leading, spacing: 14) {
                    let safe = model.number("modlib.safeMode") != 0
                    let pending = model.number("modlib.recoveryPending") != 0
                    text(safe ? "当前为无 Mod 恢复模式" : pending ? "已安排下次无 Mod 启动" : "下一次跳过用户 Mod", 21)
                    Text(safe ? "本次未加载用户 Mod，也不会自动续玩。关闭并重新打开 App，可按原勾选正常启动。"
                         : "如果 Mod 导致启动失败，可以仅在下一次启动时跳过用户 Mod。原来的勾选、资源和存档保留，恢复模式不会自动续玩。")
                        .font(.system(size: 16, weight: .medium)).fixedSize(horizontal: false, vertical: true)
                    if !safe {
                        SVWorkbenchButton(model: model, title: pending ? "取消恢复启动" : "安排无 Mod 启动", height: 44) {
                            model.action(pending ? "mod.safe-cancel" : "mod.safe-next")
                        }.disabled(busy).accessibilityIdentifier("StarDuoModRecoverySchedule")
                        if pending {
                            Text("请从最近使用的 App 中关闭 Stardew，再重新打开。")
                                .font(.system(size: 16, weight: .medium)).fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    let previous = model.text("modlib.previousFailure")
                    if !previous.isEmpty {
                        text("上次启动失败记录", 21)
                        Text(previous).font(.system(size: 14, design: .monospaced))
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }.padding(5)
            }.scrollBounceBehavior(.basedOnSize)
        }.padding(12)
    }
}
