// Compiled in the generated companion file to reuse its original game artwork.
private struct SVModLibraryPage: View {
    @ObservedObject var model: StardewDuoModel
    let close: () -> Void
    @State private var detail: Int?
    @State private var issuesOnly = false
    @State private var recoveryOpen = false
    @State private var reportToken: Int?
    @State private var settingsID: String?
    @State private var checkedPairedSelection = false
    private var busy: Bool { model.number("modlib.busy") != 0 }
    private var count: Int { max(0, model.number("modlib.count")) }
    private var needsInformation: Bool {
        model.ready && count > 0 && model.values["stardew.modlib.0.description"] == nil
    }
    private var indices: [Int] { (0..<count).filter { !issuesOnly || model.number(key($0) + ".error") != 0 } }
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
            } else if let detail, let index = (0..<count).first(where: { model.number(key($0) + ".token") == detail }) {
                VStack(spacing: 5) {
                    HStack {
                        text("Mod 详情", 22)
                        Spacer(minLength: 4)
                        SVWorkbenchButton(model: model, title: "返回列表", height: 31) { self.detail = nil }.frame(width: 90)
                    }
                    ScrollView(.vertical) { row(index, width: max(1, geometry.size.width - 28)) }
                }.padding(10)
            } else {
                library(width: geometry.size.width)
            }
        }.background(SVBox(model: model, edge: 12, dialoguePaper: true))
            .onAppear { model.action("mod.open") }
            .onChange(of: needsInformation, initial: true) { _, needed in
                if needed { model.action("mod.info") }
            }
            .task(id: count) {
                if let id = pcRemoteTestEnvironment["STARDUO_UI_TEST_MOD_DETAIL"],
                   let index = indices.first(where: { model.text(key($0) + ".id") == id }) {
                    detail = model.number(key(index) + ".token")
                }
            }
    }

    private func library(width: CGFloat) -> some View {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    text("Mod 管理", 27)
                    Spacer(minLength: 4)
                    SVWorkbenchButton(model: model, title: "恢复", height: 34) { recoveryOpen = true }
                        .frame(width: 58).accessibilityIdentifier("StarDuoModRecovery")
                    SVWorkbenchButton(model: model, title: "返回", height: 34, action: close)
                        .frame(width: 66).accessibilityIdentifier("StarDuoModLibraryDone")
                }
                HStack(spacing: 5) {
                    text(model.number("modlib.startDisabled") != 0 ? "原版模式" : model.number("modlib.safeMode") != 0 ? "恢复模式" : "已加载 \(model.number("modlib.loaded"))", 17)
                    text("内容包 \(model.number("modlib.packs"))", 17)
                    Spacer(minLength: 0)
                    SVWorkbenchButton(model: model, title: issuesOnly ? "全部" : "异常 \(model.number("modlib.failures"))",
                                      selected: issuesOnly, height: 31) { issuesOnly.toggle() }
                        .frame(width: 78).accessibilityIdentifier("StarDuoModShowIssues")
                }
                ScrollView(.vertical) {
                    LazyVStack(spacing: 7) {
                        if count == 0 { text("导入作者发布的 Mod ZIP", 20).padding(.vertical, 24) }
                        if issuesOnly && indices.isEmpty { text("本次没有加载错误", 20).padding(.vertical, 24) }
                        ForEach(indices, id: \.self) { index in
                            row(index, width: max(1, width - 28))
                        }
                    }.padding(2)
                }.scrollBounceBehavior(.basedOnSize)
                    .accessibilityIdentifier("StarDuoModLibrary")
                VStack(alignment: .leading, spacing: 4) {
                    if model.number("modlib.error") != 0 {
                        Text(model.text("modlib.message"))
                            .font(.system(size: 12, weight: .medium)).foregroundStyle(svRed)
                            .lineLimit(3)
                            .fixedSize(horizontal: false, vertical: true)
                            .accessibilityIdentifier("StarDuoModLibraryError")
                    } else {
                        text(model.text("modlib.message"), 16, width: max(1, width - 28))
                            .accessibilityIdentifier("StarDuoModLibraryMessage")
                    }
                    HStack(spacing: 6) {
                        VStack(alignment: .leading, spacing: 1) {
                            text("勾选决定下次启动", 16)
                            text("本次游戏继续原设置", 16)
                        }
                        Spacer(minLength: 0)
                        SVWorkbenchButton(model: model, title: busy ? "处理中" : "导入 ZIP", height: 39) {
                            model.action("mod.import")
                        }.frame(width: 105).disabled(busy)
                            .accessibilityIdentifier("StarDuoModImport")
                    }
                }
            }.padding(12)
    }

    private func row(_ index: Int, width: CGFloat) -> some View {
        let prefix = key(index)
        let id = model.text(prefix + ".id")
        let enabled = model.number(prefix + ".enabled") != 0
        let deleted = model.number(prefix + ".deleted") != 0
        let token = model.number(prefix + ".token")
        let toggleSelection = {
            model.action(model.number(prefix + ".enabled") != 0 ? "mod.disable" : "mod.enable", token)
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
                              indices.contains(where: { model.text(key($0) + ".id") == "StarDuo.PortraitVerification" })
                        else { return }
                        try? await Task.sleep(nanoseconds: 700_000_000)
                        guard !Task.isCancelled, !checkedPairedSelection, !busy, !deleted,
                              model.text(prefix + ".id") == id, model.number(prefix + ".token") == token else { return }
                        checkedPairedSelection = true
                        if (model.number(prefix + ".enabled") != 0) != (requested == "on") { toggleSelection() }
                    }
                Button { detail = detail == token ? nil : token } label: {
                    VStack(alignment: .leading, spacing: 2) {
                        text(model.text(prefix + ".name"), 22, width: max(1, width - 93))
                        text("v" + model.text(prefix + ".version"), 15)
                    }.frame(maxWidth: .infinity, alignment: .leading)
                        .contentShape(Rectangle())
                }.buttonStyle(.plain).accessibilityLabel(model.text(prefix + ".name") + " 详情")
                    .accessibilityIdentifier("StarDuoModDetails." + id)
                text(detail == token ? "−" : "+", 21)
                    .frame(width: 17).allowsHitTesting(false).accessibilityHidden(true)
            }
            let description = model.text(prefix + ".description")
            if !description.isEmpty && detail != token {
                Text(verbatim: description).font(.system(size: 14)).lineLimit(1)
                    .frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 6)
            }
            if detail == token {
                let art = model.text(prefix + ".preview")
                HStack(alignment: .center, spacing: 10) {
                    if !art.isEmpty {
                        Group {
                            if let image = model.images[art], image.width > 1 {
                                Image(decorative: image, scale: 1).resizable().interpolation(.none).scaledToFit()
                                    .frame(maxWidth: 115, maxHeight: 74)
                            } else { Color.clear.frame(width: 1, height: 1) }
                        }.task(id: art) { model.requestImage(art) }
                    }
                    VStack(alignment: .leading, spacing: 5) {
                        Text(verbatim: description.isEmpty ? "作者未填写功能说明" : description).font(.system(size: 15))
                            .fixedSize(horizontal: false, vertical: true)
                        if !art.isEmpty { Text(verbatim: model.text(prefix + ".caption")).font(.system(size: 12)).foregroundStyle(.secondary) }
                    }
                }.frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 6)
            }
            HStack(spacing: 5) {
                if model.number(prefix + ".error") != 0 {
                    Rectangle().fill(svRed).frame(width: 3, height: 16).accessibilityHidden(true)
                }
                text(model.text(prefix + ".runtimeLabel"), 17, width: max(1, width - 24))
                    .accessibilityIdentifier("StarDuoModRuntime." + id)
            }.padding(.leading, 6)
            if model.number(prefix + ".pending") != 0 {
                text(model.text(prefix + ".status"), 16, width: max(1, width - 18)).padding(.leading, 6)
            }
            if detail == token {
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
