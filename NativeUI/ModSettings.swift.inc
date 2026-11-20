// Standard GMCM fields use the existing companion paper and pixel text.
private struct SVModSettingsPage: View {
    @ObservedObject var model: StardewDuoModel
    let expectedID: String
    let close: () -> Void
    @State private var resetConfirmation = false
    private var session: Int { model.number("modconfig.session") }
    private var ready: Bool { model.text("modconfig.id") == expectedID && model.number("modconfig.open") != 0 }
    private func text(_ value: String, _ size: CGFloat = 20) -> some View { SVText(model: model, value: value, height: size) }
    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 6) {
                text("Mod 设置", 25)
                Spacer(minLength: 1)
                SVWorkbenchButton(model: model, title: "保存", height: 35, emphasized: true) {
                    model.action("config.save", session)
                }.frame(width: 65).disabled(!ready).accessibilityIdentifier("StarDuoModConfigSave")
                SVWorkbenchButton(model: model, title: "返回", height: 35) {
                    model.action("config.close", session); close()
                }.frame(width: 65).accessibilityIdentifier("StarDuoModConfigClose")
            }
            if ready {
                text(model.text("modconfig.name"), 20)
                ScrollView(.vertical) {
                    LazyVStack(alignment: .leading, spacing: 8) {
                        let count = max(0, model.number("modconfig.count"))
                        ForEach(0..<count, id: \.self) { index in
                            let key = "modconfig.\(index)"
                            let page = model.text(key + ".page")
                            if !page.isEmpty && (index == 0 || page != model.text("modconfig.\(index-1).page")) {
                                text(page, 22).padding(.top, 7)
                            }
                            SVModSettingField(model: model, key: key)
                        }
                        if count == 0 { text("此 Mod 尚未注册标准选项", 20) }
                    }.padding(3)
                }.scrollBounceBehavior(.basedOnSize).accessibilityIdentifier("StarDuoModConfigFields")
            } else {
                text(model.number("modconfig.error") != 0 ? "无法打开设置" : "正在读取设置", 22)
                Spacer(minLength: 0)
            }
            Text(model.text("modconfig.message"))
                .font(.system(size: 14, weight: .medium)).lineLimit(3)
                .fixedSize(horizontal: false, vertical: true)
                .foregroundStyle(model.number("modconfig.error") != 0 ? svRed : svInk)
                .accessibilityIdentifier("StarDuoModConfigMessage")
            if resetConfirmation {
                text("恢复默认并保存？", 20)
                HStack {
                    SVWorkbenchButton(model: model, title: "确认恢复", height: 38) {
                        model.action("config.reset", session); resetConfirmation = false
                    }.accessibilityIdentifier("StarDuoModConfigResetConfirm")
                    SVWorkbenchButton(model: model, title: "取消", height: 38) { resetConfirmation = false }
                }
            } else {
                SVWorkbenchButton(model: model, title: "恢复默认并保存", height: 38) { resetConfirmation = true }
                    .disabled(!ready || model.number("modconfig.canReset") == 0)
                    .accessibilityIdentifier("StarDuoModConfigReset")
            }
            if ready && model.number("modconfig.canReset") == 0 {
                Text("含标题页专用选项，请回标题页恢复默认。")
                    .font(.system(size: 12)).fixedSize(horizontal: false, vertical: true)
            }
        }.padding(12).onDisappear {
            if ready { model.action("config.close", session) }
        }
    }
}

private struct SVModSettingField: View {
    @ObservedObject var model: StardewDuoModel
    let key: String
    @State private var numericValue: Double = 0
    @State private var input = ""
    @State private var dragging = false
    @FocusState private var focused: Bool
    private var token: Int { model.number(key + ".token") }
    private var kind: String { model.text(key + ".kind") }
    private var value: String { model.text(key + ".value") }
    private var editable: Bool { model.number(key + ".editable") != 0 }
    private var identity: String { model.text("modconfig.id") + "." + model.text(key + ".field") }
    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            SVText(model: model, value: model.text(key + ".name"), height: kind == "label" ? 21 : 19)
            if kind == "bool" {
                SVWorkbenchButton(model: model, title: value.lowercased() == "true" ? "已开启" : "已关闭",
                                  selected: value.lowercased() == "true", height: 37) {
                    model.action(value.lowercased() == "true" ? "config.bool.0" : "config.bool.1", token)
                }.disabled(!editable).accessibilityIdentifier("StarDuoModConfigBool." + identity)
            } else if kind == "number" {
                let lower = Double(model.text(key + ".minimum")) ?? 0
                let upper = Double(model.text(key + ".maximum")) ?? 1
                let step = Double(model.text(key + ".step")) ?? 1
                if lower < upper && step > 0 {
                    Slider(value: $numericValue, in: lower...upper, step: step) { active in
                        dragging = active
                        if !active { model.action("config.text/\(token)/" + numericValue.description) }
                    }.tint(svWood).disabled(!editable)
                        .accessibilityIdentifier("StarDuoModConfigNumber." + identity)
                        .onChange(of: numericValue) { _, amount in
                            if abs(amount - (Double(value) ?? amount)) > 0.0000001 {
                                model.action("config.text/\(token)/" + amount.description)
                            }
                        }
                    Text(numericValue.formatted(.number.precision(.fractionLength(0...3))))
                        .font(.system(size: 14, design: .monospaced))
                }
            } else if kind == "choice" {
                let count = max(0, model.number(key + ".choices"))
                ForEach(0..<count, id: \.self) { index in
                    SVWorkbenchButton(model: model, title: model.text(key + ".choiceLabel.\(index)"),
                                      selected: value == model.text(key + ".choice.\(index)"), height: 34) {
                        model.action("config.choice/\(token)", index)
                    }.disabled(!editable).accessibilityIdentifier("StarDuoModConfigChoice." + identity + ".\(index)")
                }
            } else if kind == "text" || kind == "numeric-text" {
                TextField("", text: $input).font(.system(size: 16))
                    .textInputAutocapitalization(.never).autocorrectionDisabled()
                    .focused($focused).submitLabel(.done).onSubmit { focused = false }
                    .padding(8).background(SVBox(model: model, edge: 4, fill: svCream))
                    .disabled(!editable).accessibilityIdentifier("StarDuoModConfigText." + identity)
                    .onChange(of: input) { _, text in
                        if text != value && (kind != "numeric-text" || Double(text) != nil) {
                            model.action("config.text/\(token)/" + text)
                        }
                    }
            } else if kind == "unsupported" {
                Text(value + " · 此自定义控件暂时仅显示")
                    .font(.system(size: 13)).fixedSize(horizontal: false, vertical: true)
            }
            if model.number(key + ".titleOnly") != 0 && !editable {
                Text("仅标题页可修改").font(.system(size: 13, weight: .medium))
            }
            let tooltip = model.text(key + ".tooltip")
            if !tooltip.isEmpty {
                Text(tooltip).font(.system(size: 13)).fixedSize(horizontal: false, vertical: true)
            }
        }.padding(8).frame(maxWidth: .infinity, alignment: .leading)
            .background(SVBox(model: model, edge: 6, fill: svCream))
            .onAppear { numericValue = Double(value) ?? 0; input = value }
            .onChange(of: value) { _, current in
                if !dragging { numericValue = Double(current) ?? numericValue }
                if !focused && input != current { input = current }
            }
    }
}
