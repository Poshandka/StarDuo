"""Adapt the original companion for the standalone remote phone."""


def replace_once(source, before, after):
    if source.count(before) != 1:
        raise ValueError(f"Expected one UI source match for {before!r}")
    return source.replace(before, after)


def remote_controller(source):
    source = replace_once(source, '            if status.paired {', '            if !status.text("workspace").isEmpty {')
    start = source.index('                RemoteCompanionCanvas().id(')
    end = source.index('            } else {', start)
    source = source[:start] + '''                RemoteCompanionCanvas(menu: PcRemoteMenuActions(
                    disconnect: { status.remote.browse(); selected = ""; code = "" },
                    leave: leave))
                    .id(status.text("workspace")).ignoresSafeArea()
                    .allowsHitTesting(status.value["fresh"] as? Bool == true)
                    .accessibilityHidden(status.value["fresh"] as? Bool != true)
                    .overlay(alignment: .top) {
                        if status.value["fresh"] as? Bool != true {
                            HStack {
                                ProgressView()
                                Text("正在重新连接")
                                Button("选择主机") { status.remote.browse(); selected = ""; code = "" }
                            }
                            .font(.callout).padding(10).background(.regularMaterial, in: Capsule())
                            .accessibilityIdentifier("second-screen.reconnecting")
                        }
                    }
''' + source[end:]
    # Keep discovery above the fold. Opening a peer gets its own short page so
    # the numeric keyboard cannot cover the confirmation button in landscape.
    intro = '''                        Section {
                            Text(companionText("On Mac or iPad, open iPhone second screen and start sharing."))
                            Text(companionText("Keep both devices on the same local network and keep the game open."))
                            Label(companionText(status.text("message")), systemImage: "wifi")
                        }
'''
    source = replace_once(source, intro, '')
    pin_start = source.index('                        if !selected.isEmpty {')
    pin_end = source.index('                        Section {', pin_start)
    source = source[:pin_start] + intro + source[pin_end:]
    start = source.index('                        Section(companionText("Nearby Mac and iPad"))')
    end = source.index('                        Section {', start)
    host_list = r'''                        let saved = status.peers.filter { $0["saved"] == "1" }
                        let nearby = status.peers.filter { $0["saved"] != "1" }
                        if !saved.isEmpty {
                            Section("已配对的主机") {
                                ForEach(saved, id: \.["id"]) { peer in
                                    let id = peer["id"] ?? ""
                                    Button {
                                        selected = ""; code = ""
                                        status.remote.connect(id, code: ""); status.refresh()
                                    } label: {
                                        HStack {
                                            Label(peer["name"] ?? "Stardew", systemImage: peer["platform"] == "Mac" ? "desktopcomputer" : "ipad")
                                            Spacer()
                                            Text(peer["online"] == "1" ? "可连接" : "离线").foregroundStyle(.secondary)
                                        }
                                    }
                                    .accessibilityIdentifier("second-screen.peer." + id)
                                    .contextMenu {
                                        if peer["pairable"] == "1" {
                                            Button("重新输入配对码") { code = ""; selected = id }
                                        }
                                        Button("忘记这台主机", role: .destructive) { status.remote.forgetHost(id); status.refresh() }
                                    }
                                }
                            }
                        }
                        if !nearby.isEmpty || saved.isEmpty {
                          Section(companionText("Nearby Mac and iPad")) {
                            if nearby.isEmpty && saved.isEmpty { ProgressView(companionText("Looking for Mac or iPad")) }
                            ForEach(nearby, id: \.["id"]) { peer in
                                Button {
                                    selected = peer["id"] ?? ""; code = ""
                                } label: {
                                    Label(peer["name"] ?? "Stardew", systemImage: peer["platform"] == "Mac" ? "desktopcomputer" : "ipad")
                                }.accessibilityIdentifier("second-screen.peer." + (peer["id"] ?? ""))
                            }
                          }
                        }
'''
    source = source[:start] + host_list + source[end:]
    title = '                    .navigationTitle(companionText("Second screen"))'
    source = replace_once(source, title, title + '''
                    .navigationBarTitleDisplayMode(.inline)
                    .navigationDestination(isPresented: Binding(
                        get: { !selected.isEmpty },
                        set: { if !$0 { selected = ""; code = ""; codeFocused = false } }
                    )) {
                        peerPairing
                    }''')
    anchor = '    private func leave() {'
    pairing = r'''    private var peerPairing: some View {
        let host = status.peers.first { $0["id"] == selected }?["name"] ?? ""
        return Form {
            Section {
                SecureField(companionText("Six-digit code"), text: $code)
                    .keyboardType(.numberPad).textContentType(.oneTimeCode).focused($codeFocused)
                    .accessibilityIdentifier("second-screen.pin")
                    .onChange(of: code) { _, next in code = String(next.filter(\.isASCII).filter(\.isNumber).prefix(6)) }
            } header: { Text(verbatim: host) } footer: { Text(companionText(status.text("message"))) }
        }
        .navigationTitle(companionText("Pairing code")).navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItem(placement: .confirmationAction) {
                Button(companionText("Connect")) {
                    codeFocused = false
                    status.remote.connect(selected, code: code)
                    status.refresh()
                }.disabled(code.count != 6).accessibilityIdentifier("second-screen.connect")
            }
        }
    }
'''
    source = replace_once(source, anchor, pairing + anchor)
    changes = {
        '    func makeUIViewController(context: Context) -> RemoteCompanionController { RemoteCompanionController() }':
            '''    let menu: PcRemoteMenuActions
    func makeUIViewController(context: Context) -> RemoteCompanionController {
        let controller = RemoteCompanionController()
        controller.menu = menu
        return controller
    }''',
        '    private var companion: UIViewController!':
            '''    var menu: PcRemoteMenuActions?
    private var companion: UIViewController!
    private var physical: Bool?
    private var observingPads = false
    @objc private func updatePadPresentation() {
        guard let pad else { return }
        let host = (DMCompanionRemote.shared().snapshot["stardew.host.controller"] as? NSNumber)?.boolValue == true
        let connected = starduo_physical_pad() != 0 || host
        guard physical != connected else { return }
        physical = connected
        pad.isHidden = connected
        stardewCompanionUIState(0, connected ? 1 : 0, 1)
        view.setNeedsLayout()
    }''',
        '        stardewCompanionUIState(0, 0, 1)':
            '''        updatePadPresentation()''',
        '        super.viewWillAppear(animated)':
            '''        super.viewWillAppear(animated)
        if !observingPads {
            for name in ["StarDuoPadChanged", "StarDuoRemoteChanged"] {
                NotificationCenter.default.addObserver(self, selector: #selector(updatePadPresentation), name: .init(name), object: nil)
            }
            observingPads = true
        }
        physical = nil
        updatePadPresentation()''',
        '        dm_gamepad_reset(); dm_gamepad_remote_phone(0); stardewCompanionUIState(0, 0, 0)':
            '''        for name in ["StarDuoPadChanged", "StarDuoRemoteChanged"] {
            NotificationCenter.default.removeObserver(self, name: .init(name), object: nil)
        }
        observingPads = false
        dm_gamepad_reset(); dm_gamepad_remote_phone(0); stardewCompanionUIState(0, 0, 0)''',
        'companion = StardewCompanionBridge.makeController()':
            'companion = StardewCompanionBridge.makeController(remoteMenu: menu, backdropIn: view)',
        '    override func viewDidLayoutSubviews() {':
            '''    override func viewWillTransition(to size: CGSize, with coordinator: UIViewControllerTransitionCoordinator) {
        super.viewWillTransition(to: size, with: coordinator)
        dm_gamepad_reset()
        coordinator.animate(alongsideTransition: nil) { [weak self] _ in
            self?.view.setNeedsLayout()
            self?.pad?.setNeedsLayout()
        }
    }
    override func viewDidLayoutSubviews() {''',
    }
    for before, after in changes.items():
        source = replace_once(source, before, after)
    return source


def companion(source):
    cache = 'private final class SVItemImageCache {'
    source = replace_once(source, cache, '''@_silgen_name("starduo_slot_begin") private func starduoSlotBegin() -> UInt64
@_silgen_name("starduo_slot_end") private func starduoSlotEnd(_ start: UInt64)
''' + cache)
    source = replace_once(source, '    private let itemImages = SVItemImageCache()', '    private var itemImages = SVItemImageCache()')
    slot_method = '    func image(_ atlas: CGImage, slot: Int, cell: Int) -> CGImage? {'
    source = replace_once(source, slot_method, '''    func matching(_ previous: CGImage, _ image: CGImage, old: [NSNumber], new: [NSNumber]) -> SVItemImageCache {
        let result = SVItemImageCache()
        guard source === previous, old.count == new.count else { return result }
        result.source = image
        result.slots = slots.filter { entry in
            let i = entry.key
            return old.indices.contains(i) && old[i].int64Value == new[i].int64Value
        }
        return result
    }
''' + slot_method)
    crop = '        guard cell > 0, let original = atlas.cropping'
    source = replace_once(source, crop, '        let started = starduoSlotBegin()\n        defer { starduoSlotEnd(started) }\n' + crop)
    for count_label in ('String(count), height: min(17, edge * 0.28)',
                        r'"×\(count)", height: 20, fitWidth: quantity'):
        call = 'SVText(model: model, value: ' + count_label + ')'
        source = replace_once(source, call, call.replace('SVText(', 'SVStackQuantity('))
    # A quantity change advances input validation but keeps the native CGImage.
    # Copy the presentation so its already sharpened slot sprites survive as well.
    anchor = '    func number(_ key: String) -> Int { (geometry["stardew." + key] as? NSNumber)?.intValue ?? 0 }'
    source = replace_once(source, anchor, '''    func updatedAtlas(page: Int, image: CGImage, revision: Int64, geometry: [String: Any]) -> Self {
        var next = Self(page: page, image: image, revision: revision, geometry: geometry)
        guard self.page == page, let previous = self.image, previous.width == image.width, previous.height == image.height,
              number("ui.atlas.cell") == (geometry["stardew.ui.atlas.cell"] as? NSNumber)?.intValue else { return next }
        if previous === image {
            next.itemImages = itemImages
        } else if let session = self.geometry["stardew.ui.atlas.session"] as? String,
                  session == geometry["stardew.ui.atlas.session"] as? String,
                  let old = self.geometry["stardew.ui.atlas.slotVersions"] as? [NSNumber],
                  let new = geometry["stardew.ui.atlas.slotVersions"] as? [NSNumber] {
            next.itemImages = itemImages.matching(previous, image, old: old, new: new)
        }
        return next
    }

''' + anchor)
    for panel in ('backpack', 'chest'):
        constructor = ' = StardewPanelPresentation(page: displayedPage, image: image, revision: revision, geometry: values)'
        source = replace_once(source, panel + constructor,
                              f'{panel} = {panel}.updatedAtlas(page: displayedPage, image: image, revision: revision, geometry: values)')
    source = replace_once(source,
        'let sizes = ["leftStick": CGSize(width: geometry.stick_r * 2.2, height: geometry.stick_r * 2.2),',
        'let remotePad = dm_gamepad_remote_phone_enabled() != 0\n        let sizes = ["leftStick": remotePad ? starduo_remote_recess_size(pad, false) : CGSize(width: geometry.stick_r * 2.2, height: geometry.stick_r * 2.2),')
    source = replace_once(source,
        '"face": dm_companion_pad_face_box(geometry, geometry.face_grab).size]',
        '"face": remotePad ? starduo_remote_recess_size(pad, true) : dm_companion_pad_face_box(geometry, geometry.face_grab).size]')
    source = replace_once(source,
        'if next != recesses { recesses = next; setNeedsDisplay() }',
        '''if next != recesses {
            recesses = next
            // A 180-degree rotation can keep the same bounds while moving the buttons away from the camera.
            if remotePad { pad.setNeedsLayout(); pad.layoutIfNeeded() }
            setNeedsDisplay()
        }''')
    for size in ('geo.size', 'bounds.size'):
        source = replace_once(source, 'dm_companion_surface_make(' + size,
                              'starduo_companion_surface_make(' + size)
    changes = {
        'struct StardewDuoView: View {\n    @ObservedObject var model: StardewDuoModel':
            'struct StardewDuoView: View {\n    @ObservedObject var model: StardewDuoModel\n    var remoteMenu: PcRemoteMenuActions? = nil',
        '    static func makeController() -> UIViewController {\n        dm_gamepad_pixel_theme(1)':
            '''    static func makeController() -> UIViewController { makeController(remoteMenu: nil) }
    static func makeController(remoteMenu: PcRemoteMenuActions?, backdropIn surface: UIView? = nil) -> UIViewController {
        dm_gamepad_pixel_theme(1)''',
        '        let controller = GameHostingController(rootView: StardewDuoView(model: model))':
            '''        if let surface {
            let board = SVPanelBacking(frame: surface.bounds)
            board.showsOuterTrim = false
            board.autoresizingMask = [.flexibleWidth, .flexibleHeight]
            board.accessibilityElementsHidden = true
            surface.insertSubview(board, at: 0)
            model.remoteBoard = board
        }
        let controller = GameHostingController(rootView: StardewDuoView(model: model, remoteMenu: remoteMenu))
        if surface != nil {
            controller.loadViewIfNeeded()
            controller.view.backgroundColor = .clear
            controller.children.first?.view.backgroundColor = .clear
        }''',
        '    @Published var mapFocus: CGPoint?':
            '    @Published var mapFocus: CGPoint?\n    fileprivate weak var remoteBoard: SVPanelBacking?',
        '    @State private var drag: BagDrag?':
            '    @State private var drag: BagDrag?\n    @State private var dragConnection: String?',
        '                                itemGrid(columns: columns, edge: edge, event: event)':
            '''                                itemGrid(columns: columns, edge: edge, event: event)
                                    .id(dragConnection)''',
        '                .coordinateSpace(name: "stardewBag")':
            '''                .coordinateSpace(name: "stardewBag")
                .onAppear(perform: syncDragConnection)
                .onReceive(NotificationCenter.default.publisher(for: .init("StarDuoRemoteChanged"))) { _ in
                    syncDragConnection()
                }''',
        '    private func handleDrag(_ source: Int, _ value: DragGesture.Value, _ ended: Bool) {':
            '''    private func syncDragConnection() {
        let status = DMCompanionRemote.shared().status
        guard status["role"] as? String == "client" else { return }
        let connection = status["fresh"] as? Bool == true ? status["session"] as? String : nil
        if dragConnection != connection {
            // A cancelled touch can outlive the transport that started it.
            drag = nil
            discard = nil
            dragConnection = connection
        }
    }

    private func handleDrag(_ source: Int, _ value: DragGesture.Value, _ ended: Bool) {''',
        '        view.update(sheet: model.images["menu"], controls: !model.controlsHidden && !model.physicalController)':
            '''        let controls = !model.controlsHidden && !model.physicalController
        model.remoteBoard?.update(sheet: model.images["menu"], controls: controls)
        view.paintsBoard = model.remoteBoard == nil
        view.update(sheet: model.images["menu"], controls: model.remoteBoard == nil && controls)''',
        '    private var wood: CGImage?':
            '''    var showsOuterTrim = true
    var paintsBoard = true {
        didSet {
            guard oldValue != paintsBoard else { return }
            isOpaque = paintsBoard
            setNeedsDisplay()
        }
    }
    private var wood: CGImage?''',
        '''        cg.setFillColor(UIColor(red: 109/255, green: 66/255, blue: 20/255, alpha: 1).cgColor); cg.fill(bounds)
        if let wood {''':
            '''        if !paintsBoard { cg.clear(rect) }
        if paintsBoard {
            cg.setFillColor(UIColor(red: 109/255, green: 66/255, blue: 20/255, alpha: 1).cgColor); cg.fill(bounds)
        }
        if paintsBoard, let wood {''',
        '        cg.setFillColor(wash.cgColor); cg.fill(bounds)':
            '        if paintsBoard { cg.setFillColor(wash.cgColor); cg.fill(bounds) }',
        '''        if let sheet {
            let cap: CGFloat = 8, src:''':
            '''        if paintsBoard, showsOuterTrim, let sheet {
            let cap: CGFloat = 8, src:''',
        'dm_companion_pad_remote_phone(bounds.size, profile.scale)': 'starduo_remote_phone_pad(bounds.size, profile.scale, 0)',
        '        geometry = dm_companion_pad_primary_focus(geometry, profile.scale, dm_gamepad_remote_phone_enabled() != 0 ? 0 : 1)':
            '        if dm_gamepad_remote_phone_enabled() == 0 { geometry = dm_companion_pad_primary_focus(geometry, profile.scale, 1) }',
        '''            let deck = dm_gamepad_remote_phone_enabled() != 0 && geo.size.height > geo.size.width * 1.25
            let contentBottom = deck ? surface.content.maxY : model.dialogueActive || model.chestActive ? navBottom : navBottom - navHeight - 4''':
            '''            let navTop = navBottom - navHeight - 4
            let contentBottom = remoteMenu != nil ? min(surface.content.maxY, navTop) :
                (model.chestActive ? navBottom : navTop)
            let connectionWidth: CGFloat = remoteMenu == nil ? 0 : 44''',
        'let height = max(1, navBottom - navHeight - 10)':
            'let height = remoteMenu != nil ? content.height : max(1, navBottom - navHeight - 10)',
        '''                        .frame(width: max(1, surface.footer.width - 24), height: max(1, navHeight))
                        .position(x: surface.footer.midX, y: navBottom - navHeight / 2)
                }''':
            '''                        .frame(width: max(1, surface.footer.width - 24 - connectionWidth), height: max(1, navHeight))
                        .position(x: surface.footer.midX + connectionWidth / 2, y: navBottom - navHeight / 2)
                }
                if let remoteMenu {
                    PcRemoteConnectionMenu(model: model, actions: remoteMenu)
                        .background(SVDialogueControlArea(model: model).allowsHitTesting(false))
                        .position(x: 8 + connectionWidth / 2, y: navBottom - navHeight / 2)
                }''',
        '                let fullEdge = max(1, floor((width - 12':
            '''                let singleActionRow = dm_gamepad_remote_phone_enabled() != 0 && width >= 344 && geo.size.height < 360
                let phoneActions = dm_gamepad_remote_phone_enabled() != 0 && PcRemoteDisplay.landscapePhone
                let sideBySide = singleActionRow || phoneActions
                let narrowPhone = phoneActions && width < 344
                let actions = sideBySide ? AnyLayout(HStackLayout(spacing: 5)) : AnyLayout(VStackLayout(spacing: 6))
                let groupLayout = narrowPhone ? AnyLayout(VStackLayout(spacing: 5)) : AnyLayout(HStackLayout(spacing: 5))
                let actionsHeight = narrowPhone ? 3 * actionHeight + 10 : sideBySide ? actionHeight : 2 * actionHeight + 6
                let fullEdge = max(1, floor((width - 12''',
        '- detailHeight - 18 - 2 * actionHeight - 6)': '- detailHeight - 18 - actionsHeight)',
        'let edge = min(fullEdge, max(min(39, fullEdge), fitEdge))':
            'let edge = min(fullEdge, max(min(singleActionRow ? 44 : 39, fullEdge), fitEdge))',
        '''                    VStack(spacing: 6) {
                        HStack(spacing: 5) {
                            SVWorkbenchButton(model: model, title: "拆半"''':
            '''                    actions {
                        HStack(spacing: 5) {
                            SVWorkbenchButton(model: model, title: "拆半"''',
        '                .onTapGesture(count: 2) { recenter() }':
            '                .onChange(of: viewport) { _, _ in panStart = nil }\n                .onTapGesture(count: 2) { recenter() }',
        '                .accessibilityLabel(label(index))':
            '                .accessibilityLabel(label(index))\n                .accessibilityIdentifier((chest ? "StarDuoChestSlot." : "StarDuoBagSlot.") + String(index))',
        '    @State private var selection: Int?\n    private var count:':
            '    @State private var selection: Int?\n    @State private var readingRow: Int?\n    private var count:',
        r'''                        ForEach(0..<count, id: \.self) { questRow($0) }
                    }
                }.scrollBounceBehavior(.basedOnSize)''':
            r'''                        ForEach(0..<count, id: \.self) { questRow($0).id($0) }
                    }.scrollTargetLayout(isEnabled: dm_gamepad_remote_phone_enabled() != 0)
                }.pcRemoteReadingPosition($readingRow).scrollBounceBehavior(.basedOnSize)''',
        '''                            personRow(index)
                            if index + 1 < count {
                                Rectangle().fill(svWood.opacity(0.42)).frame(height: 1).padding(.horizontal, 8)
                            }
                        }
                    }
                }.scrollBounceBehavior(.basedOnSize)''':
            r'''                            VStack(spacing: 0) {
                                personRow(index).accessibilityIdentifier("StarDuoSocialPerson.\(index)")
                                if index + 1 < count {
                                    Rectangle().fill(svWood.opacity(0.42)).frame(height: 1).padding(.horizontal, 8)
                                }
                            }.id(index)
                        }
                    }.scrollTargetLayout(isEnabled: dm_gamepad_remote_phone_enabled() != 0)
                }.pcRemoteReadingPosition($readingRow).scrollBounceBehavior(.basedOnSize)''',
        '    @State private var category: StardewWikiCategory?':
            '    @State private var searchReadingRow: String?\n    @State private var category: StardewWikiCategory?',
        '''                            }.buttonStyle(SVPressFeedback()).accessibilityLabel(entry.name)
                        }
                    }
                }.scrollDismissesKeyboard''':
            '''                            }.buttonStyle(SVPressFeedback()).accessibilityLabel(entry.name).id(entry.id)
                        }
                    }.scrollTargetLayout(isEnabled: dm_gamepad_remote_phone_enabled() != 0)
                }.pcRemoteReadingPosition($searchReadingRow).scrollDismissesKeyboard''',
    }
    for before, after in changes.items():
        source = replace_once(source, before, after)
    # Keep each group of three and its original touch actions together.
    start = source.index('                    actions {\n                        HStack(spacing: 5) {')
    divider = source.index('                        HStack(spacing: 5) {\n                            SVWorkbenchButton(model: model, title: "制作"', start)
    end = source.index('\n                    }', divider)
    stack = source[start + len('                    actions {\n'):divider].rstrip()
    items = source[divider:end]
    def group(name, block):
        return '\n'.join(line[4:] for line in block.splitlines()).replace('HStack(spacing: 5) {', 'let ' + name + ' = groupLayout {', 1)
    groups = group('stackActions', stack) + '\n' + group('itemActions', items)
    source = source[:start] + groups + '''
                    actions {
                        if UIDevice.current.userInterfaceIdiom == .pad || PcRemoteDisplay.landscapePhone {
                            itemActions
                            stackActions
                        } else {
                            stackActions
                            itemActions
                        }''' + source[end:]
    return source


def dialogue(source):
    start = source.index('// UIKit owns the complete touch sequence')
    end = source.index('private struct SVLargeDialogue: View', start)
    source = source[:start] + source[end:]
    start = source.index('            let showContinue =')
    end = source.index('            VStack(spacing: 0)', start)
    source = source[:start] + source[end:]
    start = source.index('                if showContinue {')
    end = source.index('            }.transaction', start)
    source = source[:start] + source[end:]
    changes = {
        '    fileprivate weak var remoteBoard: SVPanelBacking?':
            '    fileprivate weak var remoteBoard: SVPanelBacking?\n    fileprivate let dialogueTouches = SVDialogueTouches()',
        'let size = min(40, max(28, width * 0.088))':
            'let size = min(40, max(28, width * 0.088)) * (PcRemoteDisplay.landscapePhone ? 1.2 : 1)',
        '        controller.view.clipsToBounds = true':
            '''        model.dialogueTouches.install(model: model, canvas: controller.view, outer: surface)
        controller.view.clipsToBounds = true''',
        '                } else if !model.dialogueActive && !model.chestActive {':
            '                } else if !model.chestActive {',
        '            .accessibilityLabel(label ?? title)\n            .accessibilityAddTraits(selected ? .isSelected : [])\n    }\n    private func openPage':
            '''            .background(SVDialogueControlArea(model: model).allowsHitTesting(false))
            .accessibilityLabel(label ?? title)
            .accessibilityAddTraits(selected ? .isSelected : [])
    }
    private func openPage''',
        '                                } else { caption }':
            '''                                } else {
                                    let spoken = caption.accessibilityElement(children: .ignore)
                                        .accessibilityLabel(Text(line)).accessibilityIdentifier("StarDuoDialogueLine")
                                    if panel.acceptsDialogueTap {
                                        spoken.accessibilityAction { model.dialogueTap("ui", presentation: panel) }
                                    } else { spoken }
                                }''',
        '            .disabled(!model.panelInputReady || panel.number("dialogue.choicesReady") == 0)':
            '''            .disabled(!model.panelInputReady || panel.number("dialogue.choicesReady") == 0)
            .accessibilityLabel(Text(panel.text(key + ".label")))
            .accessibilityIdentifier("StarDuoDialogueChoice." + String(index))''',
        '        let advance = key == "ui"':
            '''        let advance = key == "ui"
        if advance && (!presentation.acceptsDialogueTap || !dialogue.acceptsDialogueTap) { return }''',
        '        tapRegion(key, presentation: presentation, action: advance ? "dialogue_continue" : "dialogue_answer")':
            '''        if !advance, presentation.number("dialogue.indexedChoices") != 0 {
            guard let index = Int(key.dropFirst("dialogue.choice.".count)),
                  (0..<presentation.number("dialogue.count")).contains(index) else { return }
            let token = UInt64(UInt32(truncatingIfNeeded: presentation.revision)) << 32 | UInt64(index)
            engine.action("dialogue_choose", argument: Int64(bitPattern: token))
        } else {
            tapRegion(key, presentation: presentation, action: advance ? "dialogue_continue" : "dialogue_answer")
        }''',
        '    func selectPage(_ index: Int) {':
            '    func selectPage(_ index: Int, fromDock: Bool = false) {',
        '        engine.action("stardew_page", argument: Int64(index)); poll()':
            '''        if fromDock && dialogueActive {
            let token = UInt64(UInt32(truncatingIfNeeded: dialogue.revision)) << 32 | UInt64(index)
            engine.action("dialogue_browse", argument: Int64(bitPattern: token))
        } else { engine.action("stardew_page", argument: Int64(index)) }
        poll()''',
        '                if extrasOpen { model.selectPage(0) }':
            '                if extrasOpen || model.dialogueActive { model.selectPage(0, fromDock: true) }',
        'openPage(selectedPage == 1 ? 0 : 1)':
            'openPage(!model.dialogueActive && selectedPage == 1 ? 0 : 1)',
        '                extrasOpen = wikiRequest != nil || !extrasOpen':
            '                extrasOpen = model.dialogueActive || wikiRequest != nil || !extrasOpen',
        '        model.selectPage(page)\n    }\n    private func openWiki':
            '        model.selectPage(page, fromDock: true)\n    }\n    private func openWiki',
        'let keepDialogue = rawDialogue || (ready && dialogue.revision > 0':
            'let keepDialogue = rawDialogue || (number("dialogue.parked") == 0 && ready && dialogue.revision > 0',
        '''            let content = CGRect(x: surface.content.minX + 2, y: 6,
                                 width: max(1, surface.content.width - 4), height: max(1, contentBottom - 6))''':
            '''            let parked = model.number("dialogue.parked")
            let resumeHeight = max(36, min(44, navHeight))
            let pageBottom = parked == 0 ? contentBottom : min(contentBottom, navTop - resumeHeight - 4)
            let content = CGRect(x: surface.content.minX + 2, y: 6,
                                 width: max(1, surface.content.width - 4), height: max(1, pageBottom - 6))''',
        'let height = remoteMenu != nil ? content.height : max(1, navBottom - navHeight - 10)':
            'let height = content.height',
        '                        .position(x: content.midX, y: 6 + height / 2)':
            '                        .position(x: content.midX, y: content.midY)',
        '                if model.fishingActive {\n                    text(':
            '''                if parked != 0 {
                    SVWorkbenchButton(model: model, title: "返回对话", height: resumeHeight) {
                        model.action("dialogue_resume", parked)
                    }.frame(width: min(168, content.width), height: resumeHeight)
                        .position(x: content.midX, y: navTop - resumeHeight / 2)
                        .accessibilityIdentifier("StarDuoDialogueResume")
                }
                if model.fishingActive {
                    text(''',
    }
    for before, after in changes.items():
        source = replace_once(source, before, after)
    return source
