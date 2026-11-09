// SPDX-License-Identifier: GPL-3.0-or-later
// Native dual-screen presentation; pixels and state come from the player's game.
import SwiftUI
import Combine
import UIKit

@_silgen_name("dm_companion_title_id") private func companionTitleID() -> UInt64
func isStardewCompanion() -> Bool { companionTitleID() == 0x0100E65002BB8000 }

struct StardewPanelPresentation {
    let page: Int
    var image: CGImage? = nil
    var revision: Int64 = 0
    var geometry: [String: Any] = [:]

    func number(_ key: String) -> Int { (geometry["stardew." + key] as? NSNumber)?.intValue ?? 0 }
    func text(_ key: String) -> String { geometry["stardew." + key] as? String ?? "" }
    func rect(_ key: String) -> CGRect {
        CGRect(x: number(key + ".x"), y: number(key + ".y"),
               width: number(key + ".w"), height: number(key + ".h"))
    }

    var isAtlas: Bool { number("ui.atlas") != 0 }

    func itemPixels(_ index: Int, chest: Bool) -> CGImage? {
        guard isAtlas, let image else { return nil }
        let slot = index + (chest ? 36 : 0), cell = 64
        return image.cropping(to: CGRect(x: slot % 12 * cell, y: slot / 12 * cell, width: cell, height: cell))
    }

    func menuCrop(in viewport: CGSize) -> CGRect {
        let capturedCrop = rect("ui.crop")
        if !capturedCrop.isEmpty { return capturedCrop }
        let bounds = rect(page == 0 ? "bag" : "ui")
        guard bounds.width > 0, bounds.height > 0 else { return .null }
        let crop: CGRect
        switch page {
        case 0, 8:
            // Include the real tabs, close button, organize button and trash.
            // Their rectangles also back the passive backpack's touch targets.
            var inventory = bounds
            for key in (0..<10).map({ "tab.\($0)" }) + (0..<3).map({ "button.\($0)" }) {
                let part = rect("bag." + key)
                if !part.isEmpty { inventory = inventory.union(part) }
            }
            crop = inventory.insetBy(dx: -8, dy: -8)
        case StardewDuoModel.dialoguePage:
            // The original renderer draws the corners and question marker
            // beyond the rectangle used for text and touch.
            crop = CGRect(x: bounds.minX - 44, y: bounds.minY - 56,
                          width: bounds.width + 88, height: bounds.height + 92)
        default:
            // Other native pages draw tabs, titles and tooltips outside their bounds.
            crop = CGRect(x: bounds.minX - 24, y: bounds.minY - 64,
                          width: bounds.width + 104, height: bounds.height + 96)
        }
        return crop.intersection(CGRect(origin: .zero, size: viewport))
    }
}

struct StardewMapPosition: Equatable {
    var point: CGPoint? = nil
    var place = ""
}

@MainActor final class StardewDuoModel: ObservableObject {
    enum StackSplit: CaseIterable, Hashable {
        case none, one, half

        var title: String {
            switch self {
            case .none: return "正常"
            case .one: return "单个"
            case .half: return "半组"
            }
        }
    }

    static let nativePages: Set<Int> = [10, 12, 13, 14, 15, 16, 17]
    static let detachedPages: Set<Int> = [5, 8, 18, 19]
    static let tabPages = [0, 18, 4, 19, 5, 14, 15, 16, 12, 17]
    nonisolated static let mapPage = 1
    nonisolated static let dialoguePage = 20
    nonisolated static let fishingPage = 21
    nonisolated static let chestPage = 22
    nonisolated static let todayPage = 23
    nonisolated static let quickCraftPage = 24
    @Published var values: [String: Any] = [:]
    @Published var page = 0
    @Published var controlsHidden = false
    @Published var physicalController = false
    @Published var images: [String: CGImage] = [:]
    @Published private(set) var panel = StardewPanelPresentation(page: 0)
    @Published private(set) var mapPosition = StardewMapPosition()
    @Published private(set) var backpack = StardewPanelPresentation(page: 0)
    @Published private(set) var dialogue = StardewPanelPresentation(page: dialoguePage)
    @Published private var showsDialogue = false
    @Published private(set) var fishing = StardewPanelPresentation(page: fishingPage)
    @Published private(set) var chest = StardewPanelPresentation(page: chestPage)
    @Published private(set) var chestOriginal = false
    @Published private(set) var furnitureFrame: CGImage?
    @Published var stackSplit: StackSplit = .none
    @Published var session = StardewSessionStatus()
    private var blockImages: [String] = []
    private var presented = true
    private var loading = Set<String>()
    private var wantedText: [String] = []
    private var timer: Timer?
    private var dialogueLastSeen: TimeInterval = 0
    private var pageStarted = Date.timeIntervalSinceReferenceDate
    private let engine = DMCompanion.shared()
    init() { engine.start(); poll(); schedule() }
    deinit { timer?.invalidate() }
    func number(_ key: String) -> Int { (values["stardew." + key] as? NSNumber)?.intValue ?? 0 }
    func text(_ key: String) -> String { values["stardew." + key] as? String ?? "" }
    var ready: Bool { number("ready") != 0 }
    private var previewRevision: Int64 { (values["present.previewRevision"] as? NSNumber)?.int64Value ?? -1 }
    var dialogueActive: Bool { ready && showsDialogue }
    var fishingActive: Bool { ready && number("ui.fishing") != 0 }
    var chestActive: Bool { ready && number("ui.chest") != 0 }
    var panelInputReady: Bool {
        if dialogueActive && number("ui.dialogue") == 0 { return false }
        let current = dialogueActive ? dialogue : fishingActive ? fishing : chestActive ? chest : page == 0 ? backpack : panel
        let expected = dialogueActive ? Self.dialoguePage : fishingActive ? Self.fishingPage : chestActive ? Self.chestPage : page
        return current.page == expected && current.revision > 0 && current.revision == previewRevision
    }
    var multiplayer: Bool { number("multiplayer") != 0 }
    var season: String { ["春", "夏", "秋", "冬"][min(3, max(0, number("season")))] }
    var time: String { let t = number("time"); return String(format: "%02d:%02d", t / 100, t % 100) }
    var slots: Int { min(36, max(12, number("slots"))) }
    func schedule() {
        timer?.invalidate(); timer = nil
        guard presented else { return }
        timer = Timer.scheduledTimer(withTimeInterval: 1.0 / 15.0, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.poll() }
        }
        if let timer { RunLoop.main.add(timer, forMode: .common) }
    }
    func poll() {
        guard presented else { return }
        let next = engine.snapshot as? [String: Any] ?? [:]
        var nextSession = session
        nextSession.update(next, now: ProcessInfo.processInfo.systemUptime)
        if nextSession != session { session = nextSession }
        if !(next as NSDictionary).isEqual(to: values) { values = next }
        refreshMapPosition()
        let now = ProcessInfo.processInfo.systemUptime
        let rawDialogue = ready && number("ui.dialogue") != 0
        if rawDialogue { dialogueLastSeen = now }
        let keepDialogue = rawDialogue || (ready && dialogue.revision > 0 && !chestActive && !fishingActive && now - dialogueLastSeen < 0.14)
        if showsDialogue != keepDialogue { showsDialogue = keepDialogue }
        if !dialogueActive, !chestActive, Self.nativePages.contains(page), number("ui.finished") != 0,
           Date.timeIntervalSinceReferenceDate - pageStarted > 0.25 { selectPage(0); return }
        refreshPreview()
        for key in ["map", "tools", "objects", "weapons", "menu", "cursors", "cursors16", "daybg", "nightbg", "furniture"] { requestImage(key) }
        for label in ["A", "B", "X", "Y", "L", "R", "ZL", "ZR", "L3", "R3", "+", "−"] { requestImage("text/" + label) }
        for key in wantedText { requestImage(key) }

    }
    private func refreshMapPosition() {
        let position: StardewMapPosition
        if !ready || page != Self.mapPage {
            position = StardewMapPosition()
        } else if let located = values["stardew.map.located"] as? NSNumber {
            let point = located.boolValue ? CGPoint(x: number("map.x"), y: number("map.y")) : nil
            position = StardewMapPosition(point: point, place: text("map.location"))
        } else {
            // A main-screen menu suspends map sampling. Keep the last
            // position with the cached portrait until the world resumes.
            return
        }
        if mapPosition != position { mapPosition = position }
    }
    private func refreshPreview() {
        let displayedPage = dialogueActive ? Self.dialoguePage : fishingActive ? Self.fishingPage : chestActive ? Self.chestPage : page
        let stillPage = displayedPage == Self.mapPage || displayedPage == 3
        let captured = dialogueActive || fishingActive || chestActive || Self.nativePages.contains(page) || Self.detachedPages.contains(page) || stillPage || page == 0 || page == 6
        let revision = previewRevision
        let current = chestActive ? chest : displayedPage == 0 ? backpack : panel
        let atlasReady = number("ui.atlas") != 0 && current.isAtlas && current.page == displayedPage &&
            current.image != nil && current.revision == revision
        let dialogueHasFace = number("dialogue.portrait.w") > 0
        let cachedFace = dialogue.revision == revision ? dialogue.image : nil
        let stillReady = stillPage && panel.page == displayedPage && panel.revision == revision && panel.image != nil
        let wantsFrame = dialogueActive ? dialogueHasFace && cachedFace == nil : captured && !atlasReady && !stillReady
        engine.framePreview(ready && wantsFrame, hold: false)
        if !dialogueActive && dialogue.revision > 0 { dialogue = StardewPanelPresentation(page: Self.dialoguePage) }
        if !fishingActive && fishing.image != nil { fishing = StardewPanelPresentation(page: Self.fishingPage) }
        if !chestActive {
            if chest.image != nil { chest = StardewPanelPresentation(page: Self.chestPage) }
            if chestOriginal { showOriginalChest(false) }
        }
        guard ready else {
            if panel.image != nil { panel = StardewPanelPresentation(page: 0) }
            if backpack.image != nil { backpack = StardewPanelPresentation(page: 0) }
            if furnitureFrame != nil { furnitureFrame = nil }
            return
        }
        if dialogueActive {
            guard revision > 0, number("ui.dialogue") != 0,
                  (values["present.previewPage"] as? NSNumber)?.intValue == Self.dialoguePage else { return }
            let face = dialogueHasFace ? cachedFace ?? engine.copyGameFrame(revision: revision) : nil
            guard !dialogueHasFace || face != nil else { return }
            if dialogue.revision != revision ||
                dialogue.number("dialogue.choicesReady") != number("dialogue.choicesReady") ||
                dialogue.number("dialogue.selected") != number("dialogue.selected") ||
                dialogue.number("dialogue.transitioning") != number("dialogue.transitioning") ||
                dialogue.number("dialogue.canAdvance") != number("dialogue.canAdvance") ||
                dialogue.number("dialogue.expectsChoices") != number("dialogue.expectsChoices") {
                // A transition can briefly clear the native string between
                // lines. Keep the previous text and portrait on screen.
                if number("dialogue.transitioning") != 0 && text("dialogue.text").isEmpty && dialogue.revision > 0 { return }
                dialogue = StardewPanelPresentation(page: displayedPage, image: face, revision: revision, geometry: values)
            }
            return
        }
        // Keep the currently displayed page while the guest changes menus.
        // Pixel source, crop and hit regions advance together on a valid frame.
        guard !atlasReady, !stillReady, revision > 0, (values["present.previewPage"] as? NSNumber)?.intValue == displayedPage,
              let image = engine.copyGameFrame(revision: revision) else { return }
        if fishingActive {
            if fishing.image !== image || fishing.revision != revision {
                fishing = StardewPanelPresentation(page: displayedPage, image: image, revision: revision, geometry: values)
            }
        } else if chestActive {
            if chest.image !== image || chest.revision != revision {
                chest = StardewPanelPresentation(page: displayedPage, image: image, revision: revision, geometry: values)
            }
        } else if page == 6 {
            if furnitureFrame !== image { furnitureFrame = image }
        } else if page == 0 {
            if backpack.image !== image || backpack.revision != revision {
                backpack = StardewPanelPresentation(page: displayedPage, image: image, revision: revision, geometry: values)
            }
        } else if panel.page != page || panel.image !== image {
            panel = StardewPanelPresentation(page: page, image: image, revision: revision, geometry: values)
        }
    }
    func requestText(_ value: String) {
        guard !value.isEmpty else { return }
        let key = "text/" + value
        if !wantedText.contains(key) {
            wantedText.append(key)
            if wantedText.count > 256 { images.removeValue(forKey: wantedText.removeFirst()) }
        }
        requestImage(key)
    }
    func requestBlockText(_ key: String) {
        blockImages.removeAll { $0 == key }
        blockImages.append(key)
        if blockImages.count > 12 { images.removeValue(forKey: blockImages.removeFirst()) }
        requestImage(key)
    }
    func requestImage(_ key: String) {
        guard images[key] == nil, !loading.contains(key) else { return }
        loading.insert(key)
        engine.image("module:stardew/" + key) { [weak self] data, width, height in
            Task { @MainActor in
                guard let self else { return }
                self.loading.remove(key)
                if key.hasPrefix("block/"), !self.blockImages.contains(key) { return }
                guard let data, width > 0, height > 0,
                      let provider = CGDataProvider(data: data as CFData),
                      let image = CGImage(width: Int(width), height: Int(height), bitsPerComponent: 8,
                                          bitsPerPixel: 32, bytesPerRow: Int(width) * 4,
                                          space: CGColorSpaceCreateDeviceRGB(),
                                          bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue),
                                          provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent)
                else { return }
                self.images[key] = image
                if key == "menu", let tile = image.cropping(to: CGRect(x: 0, y: 256, width: 64, height: 64)) {
                    dm_gamepad_pixel_art(tile)
                }
                if key.hasPrefix("text/") { dm_gamepad_pixel_label(String(key.dropFirst(5)), image) }
            }
        }
    }
    func presentation(hidden: Bool, physical: Bool, visible: Bool) {
        controlsHidden = hidden; physicalController = physical
        if visible != presented {
            presented = visible; engine.setVisible(visible); schedule()
            if visible {
                if Self.nativePages.contains(page) { selectPage(0) } else { poll() }
            } else {
                if panel.image != nil { panel = StardewPanelPresentation(page: 0) }
                dialogue = StardewPanelPresentation(page: Self.dialoguePage)
                showsDialogue = false
                fishing = StardewPanelPresentation(page: Self.fishingPage)
                chest = StardewPanelPresentation(page: Self.chestPage)
                if chestOriginal { showOriginalChest(false) }
                furnitureFrame = nil
            }
        }
    }
    func selectPage(_ index: Int) {
        guard index < 3 || ready else { return }
        page = index; stackSplit = .none; pageStarted = Date.timeIntervalSinceReferenceDate
        if index != 0 && !Self.nativePages.contains(index) && !Self.detachedPages.contains(index) {
            panel = StardewPanelPresentation(page: index)
        }
        if index != 6 && furnitureFrame != nil { furnitureFrame = nil }
        engine.action("stardew_page", argument: Int64(index)); poll()
    }
    func action(_ name: String, _ value: Int = 0) { engine.action(name, argument: Int64(value)) }
    func craftOne(_ index: Int) {
        let frame = number("craft.frame")
        guard frame > 0, index >= 0, index < number("craft.count") else { return }
        let token = UInt64(UInt32(truncatingIfNeeded: frame)) << 32 | UInt64(index)
        engine.action("stardew_craft_one", argument: Int64(bitPattern: token))
    }
    func bagWork(_ action: String, slot: Int) {
        guard page == 0, !dialogueActive, !fishingActive, !chestActive,
              panelInputReady, number("menu") == 0, (0..<slots).contains(slot) else { return }
        let token = UInt64(UInt32(truncatingIfNeeded: backpack.revision)) << 32 | UInt64(slot)
        engine.action("stardew_bag_" + action, argument: Int64(bitPattern: token))
    }
    func showOriginalChest(_ original: Bool) {
        chestOriginal = original
        action("stardew_chest_full", original ? 1 : 0)
    }
    func dialogueTap(_ key: String, presentation: StardewPanelPresentation) {
        guard dialogueActive, panelInputReady, presentation.revision == dialogue.revision else { return }
        let advance = key == "ui"
        guard presentation.number(advance ? "dialogue.canAdvance" : "dialogue.choicesReady") != 0 else { return }
        tapRegion(key, presentation: presentation, action: advance ? "dialogue_continue" : "dialogue_answer")
    }
    func moveBag(from source: Int, to destination: Int, revision: Int64) {
        guard page == 0, !dialogueActive, !fishingActive, !chestActive, panelInputReady,
              number("menu") == 0, backpack.revision == revision,
              (0..<slots).contains(source), (0..<slots).contains(destination), source != destination,
              backpack.number("bag.item.\(source).count") > 0 else { return }
        let token = UInt64(UInt32(truncatingIfNeeded: revision)) << 32 | UInt64(destination << 16 | source)
        engine.action("stardew_bag_move", argument: Int64(bitPattern: token))
    }
    func tapRegion(_ key: String, presentation: StardewPanelPresentation, action: String = "menu_down") {
        let region = presentation.rect(key)
        guard !region.isEmpty else { return }
        menuTouch(action, CGPoint(x: region.midX, y: region.midY), presentation: presentation)
    }
    func menuTouch(_ name: String, _ point: CGPoint, presentation: StardewPanelPresentation) {
        guard panelInputReady, presentation.revision == previewRevision else { return }
        var action = name
        if Self.detachedPages.contains(presentation.page) {
            func region(_ key: String) -> CGRect {
                CGRect(x: presentation.number("bag." + key + ".x"), y: presentation.number("bag." + key + ".y"),
                       width: presentation.number("bag." + key + ".w"), height: presentation.number("bag." + key + ".h"))
            }
            if name == "menu_down" {
                if region("button.2").contains(point) { selectPage(0); return }
                if presentation.page != 19,
                   let tab = Self.tabPages.indices.first(where: { region("tab.\($0)").contains(point) }) {
                    let destination = tab == 0 && (presentation.page == 5 || presentation.page == 8) ? 8 : Self.tabPages[tab]
                    if destination != page { selectPage(destination) }
                    return
                }
                if presentation.page == 8, stackSplit != .none,
                   (0..<slots).contains(where: { region("slot.\($0)").contains(point) }) {
                    action = stackSplit == .one ? "menu_split_one" : "menu_split_half"
                }
            }
        }
        let x = min(8191, max(0, Int(point.x))), y = min(8191, max(0, Int(point.y)))
        let token = UInt64(UInt32(truncatingIfNeeded: presentation.revision)) << 32
        engine.action(action, argument: Int64(bitPattern: token | UInt64(y << 16 | x)))
    }
    func fishingTouch(_ kind: String, presentation: StardewPanelPresentation) {
        if kind == "down", fishingActive, panelInputReady, presentation.revision == previewRevision {
            engine.action("fishing_hold", argument: presentation.revision)
        } else if kind == "up" || kind == "cancel" {
            engine.action("fishing_release", argument: 0)
        }
    }
    func press(_ button: String) { engine.action("host.press." + button, argument: 120) }
    func selectSlot(_ index: Int) {
        guard backpack.number("bag.item.\(index).count") > 0 else { return }
        bagWork("equip", slot: index)
    }
    func itemName(_ slot: Int) -> String {
        let displayName = (chestActive ? chest : backpack).text("bag.item.\(slot).name")
        if !displayName.isEmpty { return displayName }
        let id = text("item.\(slot).id")
        let names = ["Axe": "斧头", "Hoe": "锄头", "Pickaxe": "镐子", "WateringCan": "浇水壶", "Scythe": "镰刀", "FishingRod": "鱼竿", "ReturnScepter": "回程魔杖"]
        let name = text("item.\(slot).name")
        return names[id] ?? names[name] ?? name
    }
    func sprite(_ slot: Int) -> CGImage? {
        let index = max(0, number("item.\(slot).index"))
        let kind = min(2, max(0, number("item.\(slot).kind")))
        guard let sheet = images[["objects", "tools", "weapons"][kind]] else { return nil }
        let columns = sheet.width / 16
        let rect = CGRect(x: (index % columns) * 16, y: (index / columns) * 16, width: 16, height: 16)
        return sheet.cropping(to: rect)
    }
}

// The palette is sampled from MenuTiles, and all icons/frame pixels are decoded
// from the same RomFS as the running game. Text uses its SpriteFont/BMFont glyphs.
private let svInk = Color(red: 85/255, green: 40/255, blue: 28/255)
private let svQuestBlue = Color(red: 0, green: 0, blue: 139/255) // QuestLog's DarkBlue
private let svWood = Color(red: 140/255, green: 65/255, blue: 22/255)
private let svPaper = Color(red: 255/255, green: 211/255, blue: 139/255)
private let svCream = Color(red: 255/255, green: 226/255, blue: 166/255)
private let svHoney = Color(red: 255/255, green: 190/255, blue: 94/255)
private let svTray = Color(red: 215/255, green: 153/255, blue: 92/255)
private let svQuiet = Color(red: 239/255, green: 186/255, blue: 119/255)
private let svGround = Color(red: 64/255, green: 38/255, blue: 26/255)
private let svRed = Color(red: 210/255, green: 40/255, blue: 30/255)
private struct SVTextScale: EnvironmentKey { static let defaultValue: CGFloat = 1 }
private extension EnvironmentValues {
    var stardewTextScale: CGFloat {
        get { self[SVTextScale.self] }
        set { self[SVTextScale.self] = newValue }
    }
}

// One original MenuTiles wood surface spans content, controls and navigation.
// Recesses follow the actual pad's public editing handles, including user offsets.
private struct SVPanelBoard: UIViewRepresentable {
    @ObservedObject var model: StardewDuoModel
    func makeUIView(context: Context) -> SVPanelBacking { SVPanelBacking() }
    func updateUIView(_ view: SVPanelBacking, context: Context) {
        view.update(sheet: model.images["menu"], controls: !model.controlsHidden && !model.physicalController)
    }
}
private final class SVPanelBacking: UIView {
    private struct Recess: Equatable { var centre: CGPoint; var radius: CGFloat }
    private var sheet: CGImage?
    private var wood: CGImage?
    private var controls = true
    private var recesses: [Recess] = []
    private weak var pad: UIView?
    private var previousSize = CGSize.zero
    private var profile = TouchControlProfile.load(true)
    private var observer: NSObjectProtocol?
    override init(frame: CGRect) {
        super.init(frame: frame); isUserInteractionEnabled = false; isOpaque = true
        observer = NotificationCenter.default.addObserver(forName: Notification.Name("DmTouchProfileChanged"), object: nil, queue: .main) { [weak self] _ in
            guard let self else { return }; self.profile = TouchControlProfile.load(true); self.syncRecesses()
        }
    }
    required init?(coder: NSCoder) { fatalError() }
    deinit { if let observer { NotificationCenter.default.removeObserver(observer) } }
    func update(sheet: CGImage?, controls: Bool) {
        if self.sheet !== sheet {
            self.sheet = sheet
            // The undecorated left portion of the original 1.6 wooden menu rail.
            wood = sheet?.cropping(to: CGRect(x: 0, y: 1024, width: 64, height: 64))
            setNeedsDisplay()
        }
        if self.controls != controls { self.controls = controls; setNeedsDisplay() }
        syncRecesses()
    }
    override func layoutSubviews() {
        super.layoutSubviews()
        if previousSize != bounds.size { previousSize = bounds.size; setNeedsDisplay() }
        syncRecesses()
    }
    private func findPad(_ root: UIView) -> UIView? {
        if let type = NSClassFromString("DmGamepad"), root.isKind(of: type) { return root }
        for child in root.subviews { if let found = findPad(child) { return found } }
        return nil
    }
    private func syncRecesses() {
        guard controls, let window, bounds.width > 0 else {
            if !recesses.isEmpty { recesses = []; setNeedsDisplay() }; return
        }
        if pad?.window !== window { pad = findPad(window) }
        guard let pad else { return }
        let surface = dm_companion_surface_make(bounds.size, 2)
        let geometry = dm_companion_pad_emphasized(dm_companion_pad_geometry_regions(bounds.size, profile.scale, surface.left, surface.right), profile.scale)
        let radii = ["leftStick": geometry.stick_r * 1.25, "rightStick": geometry.right_r * 1.25,
                     "dpad": geometry.dpad_r * 1.3, "face": geometry.face_gap + geometry.face_r * 1.3]
        let rows = dm_touch_controls_handles(pad) as? [[String: Any]] ?? []
        let next: [Recess] = rows.compactMap { row in
            guard let id = row["id"] as? String, let radius = radii[id],
                  let x = row["x"] as? NSNumber, let y = row["y"] as? NSNumber else { return nil }
            let point = pad.convert(CGPoint(x: x.doubleValue * pad.bounds.width, y: y.doubleValue * pad.bounds.height), to: self)
            return Recess(centre: point, radius: radius)
        }
        if next != recesses { recesses = next; setNeedsDisplay() }
    }
    private func stepped(_ rect: CGRect, pixel: CGFloat) -> CGPath {
        let x = rect.minX, y = rect.minY, w = rect.width, h = rect.height, p = pixel
        let points: [CGPoint] = [CGPoint(x: x+2*p, y: y), CGPoint(x: x+w-2*p, y: y),
            CGPoint(x: x+w-2*p, y: y+p), CGPoint(x: x+w-p, y: y+p), CGPoint(x: x+w-p, y: y+2*p), CGPoint(x: x+w, y: y+2*p),
            CGPoint(x: x+w, y: y+h-2*p), CGPoint(x: x+w-p, y: y+h-2*p), CGPoint(x: x+w-p, y: y+h-p), CGPoint(x: x+w-2*p, y: y+h-p), CGPoint(x: x+w-2*p, y: y+h),
            CGPoint(x: x+2*p, y: y+h), CGPoint(x: x+2*p, y: y+h-p), CGPoint(x: x+p, y: y+h-p), CGPoint(x: x+p, y: y+h-2*p), CGPoint(x: x, y: y+h-2*p),
            CGPoint(x: x, y: y+2*p), CGPoint(x: x+p, y: y+2*p), CGPoint(x: x+p, y: y+p), CGPoint(x: x+2*p, y: y+p)]
        let path = CGMutablePath(); path.addLines(between: points); path.closeSubpath(); return path
    }
    private func draw(_ image: CGImage, in rect: CGRect, context: CGContext) {
        context.saveGState(); context.translateBy(x: rect.minX, y: rect.maxY); context.scaleBy(x: 1, y: -1)
        context.draw(image, in: CGRect(origin: .zero, size: rect.size)); context.restoreGState()
    }
    override func draw(_ rect: CGRect) {
        guard let cg = UIGraphicsGetCurrentContext() else { return }
        cg.interpolationQuality = .none; cg.setShouldAntialias(false)
        cg.setFillColor(UIColor(red: 109/255, green: 66/255, blue: 20/255, alpha: 1).cgColor); cg.fill(bounds)
        if let wood {
            let tile: CGFloat = 128
            for y in stride(from: CGFloat(0), to: bounds.height, by: tile) {
                for x in stride(from: CGFloat(0), to: bounds.width, by: tile) {
                    draw(wood, in: CGRect(x: x, y: y, width: tile, height: tile), context: cg)
                }
            }
        }
        cg.setFillColor(UIColor(white: 0, alpha: 0.13).cgColor); cg.fill(bounds)
        for recess in recesses {
            let box = CGRect(x: recess.centre.x-recess.radius, y: recess.centre.y-recess.radius, width: recess.radius*2, height: recess.radius*2)
            cg.setFillColor(UIColor(red: 1, green: 0.78, blue: 0.42, alpha: 0.24).cgColor)
            cg.addPath(stepped(box.offsetBy(dx: 0, dy: 2), pixel: 2)); cg.fillPath()
            cg.setFillColor(UIColor(white: 0, alpha: 0.3).cgColor)
            cg.addPath(stepped(box.offsetBy(dx: 0, dy: -2), pixel: 2)); cg.fillPath()
            cg.setFillColor(UIColor(red: 0.28, green: 0.15, blue: 0.07, alpha: 0.42).cgColor)
            cg.addPath(stepped(box, pixel: 2)); cg.fillPath()
        }
        // Reuse the same original stepped trim as the inventory and key faces.
        if let sheet {
            let cap: CGFloat = 8, src: [CGFloat] = [0, 16, 48, 64]
            let dx: [CGFloat] = [0, cap, bounds.width-cap, bounds.width]
            let dy: [CGFloat] = [0, cap, bounds.height-cap, bounds.height]
            for y in 0..<3 { for x in 0..<3 where x != 1 || y != 1 {
                if let piece = sheet.cropping(to: CGRect(x: src[x], y: 256+src[y], width: src[x+1]-src[x], height: src[y+1]-src[y])) {
                    draw(piece, in: CGRect(x: dx[x], y: dy[y], width: dx[x+1]-dx[x], height: dy[y+1]-dy[y]), context: cg)
                }
            } }
        }
    }
}

private struct SVText: View {
    @ObservedObject var model: StardewDuoModel
    @Environment(\.stardewTextScale) private var scale
    let value: String
    var height: CGFloat = 22
    var fitWidth: CGFloat? = nil
    var body: some View {
        let glyphHeight = height * scale
        Group {
            if let image = model.images["text/" + value] {
                let aspect = CGFloat(image.width) / CGFloat(image.height)
                let fittedHeight = min(glyphHeight, (fitWidth ?? .infinity) / aspect)
                Image(decorative: image, scale: 1).resizable().interpolation(.none)
                    .frame(width: aspect * fittedHeight, height: fittedHeight)
            } else {
                Text(value).font(.system(size: glyphHeight * 0.66, weight: .medium, design: .monospaced))
                    .lineLimit(fitWidth == nil ? nil : 1).minimumScaleFactor(0.65).frame(maxWidth: fitWidth)
            }
        }.frame(height: glyphHeight).accessibilityElement(children: .ignore).accessibilityLabel(value).accessibilityHidden(false)
            .task(id: value) { model.requestText(value) }
    }
}

// Nine-slice the original inventory tile. Integer edge widths and nearest
// sampling preserve its small stepped corners at every folding-phone size.
private struct SVBox: View {
    @ObservedObject var model: StardewDuoModel
    var edge: CGFloat = 10
    var dialoguePaper = false
    var fill: Color? = nil
    var body: some View {
        Canvas { context, size in
            let frame = CGRect(origin: .zero, size: size)
            // DialogueBox.drawBox uses this original Cursors tile for its paper.
            if let fill {
                context.fill(Path(frame), with: .color(fill))
            } else if dialoguePaper, let paper = model.images["cursors"]?.cropping(to: CGRect(x: 306, y: 320, width: 16, height: 16)) {
                context.draw(Image(decorative: paper, scale: 1).interpolation(.none), in: frame)
            } else {
                context.fill(Path(frame), with: .color(svPaper))
            }
            guard let sheet = model.images["menu"] else { return }
            let cap = min(edge, min(size.width, size.height) / 3)
            let src = [0.0, 16.0, 48.0, 64.0]
            let dx = [0.0, cap, size.width-cap, size.width]
            let dy = [0.0, cap, size.height-cap, size.height]
            for y in 0..<3 { for x in 0..<3 {
                if x == 1 && y == 1 { continue }
                let rect = CGRect(x: src[x], y: 256 + src[y], width: src[x+1]-src[x], height: src[y+1]-src[y])
                if let tile = sheet.cropping(to: rect) {
                    context.withCGContext { cg in
                        cg.interpolationQuality = .none
                        cg.saveGState()
                        cg.translateBy(x: dx[x], y: dy[y+1]); cg.scaleBy(x: 1, y: -1)
                        cg.draw(tile, in: CGRect(x: 0, y: 0, width: dx[x+1]-dx[x], height: dy[y+1]-dy[y]))
                        cg.restoreGState()
                    }
                }
            } }
        }.allowsHitTesting(false).accessibilityHidden(true)
    }
}

private struct SVSprite: View {
    @ObservedObject var model: StardewDuoModel
    let sheet: String
    let rect: CGRect
    var body: some View {
        if let image = model.images[sheet]?.cropping(to: rect) {
            Image(decorative: image, scale: 1).resizable().interpolation(.none).scaledToFit()
        }
    }
}

private enum SVGlyph {
    case bag, map, quest, today, calendar, social, more, forward
}

private struct SVPixelIcon: View {
    @ObservedObject var model: StardewDuoModel
    let glyph: SVGlyph

    var body: some View {
        Group {
            switch glyph {
            case .bag:
                SVSprite(model: model, sheet: "menu", rect: CGRect(x: 128, y: 576, width: 64, height: 64))
            case .map:
                SVSprite(model: model, sheet: "cursors", rect: CGRect(x: 48, y: 368, width: 16, height: 16))
            case .quest:
                SVSprite(model: model, sheet: "cursors", rect: CGRect(x: 162, y: 440, width: 16, height: 16))
            case .today:
                SVSprite(model: model, sheet: "cursors", rect: CGRect(x: 120, y: 468, width: 16, height: 16))
            case .calendar:
                ZStack {
                    SVBox(model: model, edge: 3, fill: svPaper)
                    VStack(spacing: 2) {
                        Rectangle().fill(svRed).frame(height: 3)
                        HStack(spacing: 2) {
                            ForEach(0..<3) { _ in Rectangle().fill(svWood).frame(width: 2, height: 2) }
                        }
                    }.padding(3)
                }.padding(1)
            case .social:
                SVSprite(model: model, sheet: "cursors", rect: CGRect(x: 211, y: 428, width: 7, height: 6))
                    .padding(2)
            case .more:
                HStack(spacing: 2) {
                    ForEach(0..<3) { _ in Rectangle().fill(svWood).frame(width: 3, height: 3) }
                }
            case .forward:
                SVSprite(model: model, sheet: "cursors", rect: CGRect(x: 365, y: 495, width: 12, height: 11))
            }
        }.accessibilityHidden(true).allowsHitTesting(false)
    }
}

private struct SVPressFeedback: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label.overlay {
            if configuration.isPressed {
                Rectangle().fill(svInk.opacity(0.13)).padding(3).allowsHitTesting(false)
            }
        }
    }
}

private struct SVGameTextBlock: View {
    @ObservedObject var model: StardewDuoModel
    let value: String
    let width: CGFloat
    let size: CGFloat
    var tint: Color? = nil

    var body: some View {
        let text = value.replacingOccurrences(of: "^", with: "\n")
        let scale = size / 33
        let wrap = max(64, min(2048, Int(width / scale)))
        let key = "block/\(wrap)/\(text)"
        Group {
            if let image = model.images[key] {
                Image(decorative: image, scale: 1).renderingMode(tint == nil ? .original : .template)
                    .resizable().interpolation(.none)
                    .frame(width: min(width, CGFloat(image.width) * scale), height: CGFloat(image.height) * scale)
            } else {
                Text(verbatim: text).font(.system(size: size * 0.72, weight: .medium))
                    .fixedSize(horizontal: false, vertical: true)
            }
        }.foregroundStyle(tint ?? svInk).frame(width: width, alignment: .leading)
            .accessibilityElement(children: .ignore).accessibilityLabel(text)
            .task(id: key) { model.requestBlockText(key) }
    }
}

private struct SVDialogueSpeaker: View {
    @ObservedObject var model: StardewDuoModel
    let face: CGImage?
    let name: String
    let width: CGFloat

    var body: some View {
        VStack(spacing: 3) {
            if let face {
                ZStack {
                    // Crop the square and the scroll from the original DialogueBox portrait panel.
                    if model.images["cursors"] != nil {
                        SVSprite(model: model, sheet: "cursors", rect: CGRect(x: 603, y: 414, width: 74, height: 74))
                    } else { SVBox(model: model, edge: 6) }
                    Image(decorative: face, scale: 1).resizable().interpolation(.none).scaledToFit()
                        .frame(width: width * 64 / 74, height: width * 64 / 74)
                }.frame(width: width, height: width).accessibilityHidden(true)
            }
            if !name.isEmpty {
                let height = max(18, width * 19 / 105)
                ZStack {
                    if model.images["cursors"] != nil {
                        SVSprite(model: model, sheet: "cursors", rect: CGRect(x: 588, y: 489, width: 105, height: 19))
                    } else { SVBox(model: model, edge: 5) }
                    SVText(model: model, value: name, height: min(18, height * 0.73), fitWidth: max(1, width - 17))
                }.frame(width: width, height: height)
            }
        }.frame(width: width)
    }
}

private struct SVLargeDialogue: View {
    @ObservedObject var model: StardewDuoModel
    let panel: StardewPanelPresentation
    var body: some View {
        GeometryReader { geometry in
            let width = max(1, geometry.size.width - 28)
            let size = min(40, max(28, width * 0.088))
            let count = min(32, max(0, panel.number("dialogue.count")))
            let face = panel.image
            let speaker = panel.text("dialogue.speaker")
            let line = panel.text("dialogue.text")
            let faceWidth = face == nil && speaker.isEmpty ? 0 : min(170, width * 0.36)
            let showContinue = count == 0 && !line.isEmpty && panel.number("dialogue.expectsChoices") == 0
            let canContinue = model.panelInputReady && panel.number("dialogue.canAdvance") != 0 && showContinue
            VStack(spacing: 0) {
                ScrollViewReader { scroll in
                    ScrollView(.vertical) {
                        VStack(alignment: .leading, spacing: 10) {
                            HStack(alignment: .top, spacing: 12) {
                                let caption = SVGameTextBlock(model: model, value: line,
                                    width: max(1, width - (faceWidth > 0 ? faceWidth + 12 : 0)), size: size)
                                if line.isEmpty {
                                    SVText(model: model, value: "正在读取对话", height: 21)
                                } else { caption }
                                if faceWidth > 0 {
                                    SVDialogueSpeaker(model: model, face: face, name: speaker, width: faceWidth)
                                }
                            }.id("dialogue-top")
                            if count > 0 {
                                SVText(model: model, value: "选择回答", height: 18)
                                ForEach(0..<count, id: \.self) { index in
                                    answer(index, width: width, size: size)
                                }
                            }
                        }.padding(.horizontal, 14).padding(.vertical, 13)
                            .frame(maxWidth: .infinity, alignment: .leading)
                    }.defaultScrollAnchor(.top).scrollBounceBehavior(.basedOnSize)
                        .onChange(of: line) { _, _ in
                            withTransaction(Transaction(animation: nil)) { scroll.scrollTo("dialogue-top", anchor: .top) }
                        }
                }
                if showContinue {
                    SVWorkbenchButton(model: model, title: "继续", height: 48, emphasized: true, glyph: .forward) {
                        if canContinue { model.dialogueTap("ui", presentation: panel) }
                    }.disabled(!canContinue).padding(.horizontal, 14).padding(.vertical, 10)
                        .background(alignment: .top) {
                            Rectangle().fill(svWood.opacity(0.45)).frame(height: 1).padding(.horizontal, 14)
                        }
                }
            }.transaction { $0.animation = nil }
        }
    }

    private func answer(_ index: Int, width: CGFloat, size: CGFloat) -> some View {
        let key = "dialogue.choice.\(index)"
        let selected = panel.number("dialogue.selected") == index
        return Button { model.dialogueTap(key, presentation: panel) } label: {
            SVGameTextBlock(model: model, value: panel.text(key + ".label"), width: max(1, width - 24), size: size)
                .padding(.horizontal, 12).padding(.vertical, 7)
                .frame(minHeight: 54, alignment: .leading)
                .background(SVBox(model: model, edge: 7, fill: selected ? svHoney : svCream))
                .overlay(alignment: .leading) {
                    if selected { Rectangle().fill(svRed).frame(width: 3).padding(6).allowsHitTesting(false) }
                }.contentShape(Rectangle())
        }.buttonStyle(SVPressFeedback())
            .disabled(!model.panelInputReady || panel.number("dialogue.choicesReady") == 0)
            .accessibilityAddTraits(selected ? .isSelected : [])
    }
}

struct StardewDuoView: View {
    @ObservedObject var model: StardewDuoModel
    @StateObject private var wikiStore = StardewWikiStore()
    @State private var wikiRequest: StardewWikiReference?
    @State private var farmHelpers = false
    @State private var sessionOpen = false
    @State private var extrasOpen = false
    @State private var updatesOpen = false
    private var wikiCovered: Bool {
        !model.ready || model.dialogueActive || model.fishingActive || model.chestActive
    }

    var body: some View {
        GeometryReader { geo in
            let surface = dm_companion_surface_make(geo.size, model.controlsHidden || model.physicalController ? 0 : 2)
            let navHeight = min(46, surface.footer.height * 0.85)
            let bottomGap = min(14, max(8, surface.footer.height - navHeight))
            let navBottom = geo.size.height - bottomGap
            let contentBottom = model.dialogueActive || model.chestActive ? navBottom : navBottom - navHeight - 4
            let content = CGRect(x: surface.content.minX + 2, y: 6,
                                 width: max(1, surface.content.width - 4), height: max(1, contentBottom - 6))
            ZStack(alignment: .topLeading) {
                SVPanelBoard(model: model).allowsHitTesting(false).accessibilityHidden(true)
                Group {
                    if model.dialogueActive {
                        SVLargeDialogue(model: model, panel: model.dialogue)
                            .padding(4)
                            .background(SVBox(model: model, edge: 8, dialoguePaper: true))
                    } else if model.fishingActive {
                        liveMenuPage(model.fishing)
                    } else if model.chestActive {
                        SVChestWorkbench(model: model)
                    } else if wikiRequest != nil {
                        Color.clear
                    } else if sessionOpen {
                        sessionPage.background(SVBox(model: model))
                    } else if extrasOpen {
                        extrasPage
                    } else {
                        switch model.page {
                        case 0: SVBackpackWorkbench(model: model, openWiki: openWiki)
                        case StardewDuoModel.mapPage: SVValleyMap(model: model)
                        case 2: skillsPage
                        case 3, 4, 7, 11: SVNotebookPanel(model: model, width: content.width, openWiki: openWiki).id(model.page)
                        case 6: furniturePage
                        case 9: helpersPage
                        case StardewDuoModel.todayPage: todayPage
                        case StardewDuoModel.quickCraftPage: SVQuickCraft(model: model)
                        default: SVBackpackWorkbench(model: model, openWiki: openWiki)
                        }
                    }
                }
                .environment(\.stardewTextScale, min(1.28, max(1, content.width / 310)))
                .frame(width: content.width, height: content.height)
                .position(x: content.midX, y: content.midY)
                if let wikiRequest {
                    let height = max(1, navBottom - navHeight - 10)
                    SVWikiPage(model: model, store: wikiStore, start: wikiRequest,
                               covered: wikiCovered) { self.wikiRequest = nil }
                        .environment(\.stardewTextScale, min(1.28, max(1, content.width / 310)))
                        .frame(width: content.width, height: height)
                        .position(x: content.midX, y: 6 + height / 2)
                        .opacity(wikiCovered ? 0 : 1)
                        .allowsHitTesting(!wikiCovered)
                        .accessibilityHidden(wikiCovered)
                }
                if model.fishingActive {
                    text("按住抬起绿条，松开下落", 22)
                        .frame(width: min(280, surface.content.width), height: navHeight)
                        .background(SVBox(model: model, edge: 7))
                        .position(x: surface.footer.midX, y: navBottom - navHeight / 2)
                        .allowsHitTesting(false)
                } else if model.number("title") != 0 {
                    shortcut("检查更新") { updatesOpen = true }
                        .frame(width: min(200, surface.content.width), height: navHeight)
                        .background(SVBox(model: model, edge: 7))
                        .position(x: surface.footer.midX, y: navBottom - navHeight / 2)
                } else if !model.dialogueActive && !model.chestActive {
                    classicShortcuts
                        .frame(width: max(1, surface.footer.width - 24), height: max(1, navHeight))
                        .position(x: surface.footer.midX, y: navBottom - navHeight / 2)
                }
            }.foregroundStyle(svInk).clipped()
        }.ignoresSafeArea()
            .sheet(isPresented: $updatesOpen) { StardewUpdateView() }
            .onChange(of: model.ready) { _, ready in if !ready { wikiRequest = nil } }
    }
    private var classicShortcuts: some View {
        let selectedPage = sessionOpen || extrasOpen || wikiRequest != nil ? -1 : model.page
        return HStack(spacing: 4) {
            dockTab("背包", glyph: .bag, label: "常驻背包",
                    selected: selectedPage == 0 || selectedPage == StardewDuoModel.quickCraftPage) { openPage(0) }
            dockTab("地图", glyph: .map, selected: selectedPage == 1) { openPage(selectedPage == 1 ? 0 : 1) }
            dockTab("任务", glyph: .quest, label: "任务与委托", selected: selectedPage == 7 || selectedPage == 11) { openPage(7) }
            dockTab("日历", glyph: .calendar, selected: selectedPage == 3 || selectedPage == StardewDuoModel.todayPage) { openPage(3) }
            dockTab("社交", glyph: .social, selected: selectedPage == 4) { openPage(4) }
            dockTab("更多", glyph: .more, label: "更多功能",
                    selected: wikiRequest != nil || extrasOpen || sessionOpen || [2, 6, 9].contains(selectedPage)) {
                extrasOpen = wikiRequest != nil || !extrasOpen
                wikiRequest = nil
                sessionOpen = false
                if extrasOpen { model.selectPage(0) }
            }
        }.padding(.horizontal, 5).padding(.vertical, 4)
            .background(SVBox(model: model, edge: 7, fill: svQuiet))
    }
    private func dockTab(_ title: String, glyph: SVGlyph, label: String? = nil, selected: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 4) {
                    SVPixelIcon(model: model, glyph: glyph).frame(width: 20, height: 20)
                    SVText(model: model, value: title, height: 22)
                }.fixedSize(horizontal: true, vertical: false)
                VStack(spacing: 0) {
                    SVPixelIcon(model: model, glyph: glyph).frame(width: 15, height: 15)
                    SVText(model: model, value: title, height: 16)
                }
            }.frame(maxWidth: .infinity, maxHeight: .infinity)
                .background {
                    if selected { SVBox(model: model, edge: 5, fill: svHoney) }
                }.contentShape(Rectangle())
        }.buttonStyle(SVPressFeedback())
            .accessibilityLabel(label ?? title)
            .accessibilityAddTraits(selected ? .isSelected : [])
    }
    private func openPage(_ page: Int) {
        wikiRequest = nil
        sessionOpen = false
        extrasOpen = false
        model.selectPage(page)
    }
    private func openWiki(_ reference: StardewWikiReference) {
        guard !wikiCovered else { return }
        wikiRequest = reference
    }
    private func shortcut(_ title: String, label: String? = nil, selected: Bool = false,
                          action: @escaping () -> Void) -> some View {
        Button(action: action) {
            ViewThatFits(in: .horizontal) {
                text(title, 24)
                text(title, 18)
                Text(title).font(.system(size: 11)).lineLimit(1).minimumScaleFactor(0.5)
            }
                .padding(.horizontal, 2)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .background(alignment: .bottom) {
                    if selected { Rectangle().fill(svWood).frame(height: 2).padding(.horizontal, 7).padding(.bottom, 5) }
                }
                .contentShape(Rectangle())
        }.buttonStyle(.plain)
            .accessibilityLabel(label ?? title)
            .accessibilityAddTraits(selected ? .isSelected : [])
    }
    private func text(_ value: String, _ height: CGFloat = 22) -> some View { SVText(model: model, value: value, height: height) }
    private var extrasPage: some View {
        ScrollView(.vertical) {
            VStack(alignment: .leading, spacing: 12) {
                text("更多功能", 27)
                LazyVGrid(columns: [GridItem(.flexible()), GridItem(.flexible())], spacing: 8) {
                    SVWorkbenchButton(model: model, title: "百科", height: 48, emphasized: true, glyph: .quest) {
                        openWiki(StardewWikiReference(title: ""))
                    }.disabled(!model.ready)
                    ForEach([2, 6, 9], id: \.self) { page in
                        let name = [2: "技能", 6: "家具", 9: "农场辅助"][page] ?? ""
                        SVWorkbenchButton(model: model, title: name, height: 48) { openPage(page) }
                    }
                    SVWorkbenchButton(model: model, title: "合作与存档", height: 48) {
                        extrasOpen = false
                        sessionOpen = true
                    }
                }
            }.padding(14)
        }.background(SVBox(model: model, edge: 12, dialoguePaper: true))
    }
    private var todayPage: some View {
        ScrollView(.vertical) {
            VStack(alignment: .leading, spacing: 12) {
                HStack {
                    text("今日待办", 28)
                    Spacer(minLength: 4)
                    smallButton("返回日历") { openPage(3) }
                }
                text("第 \(model.number("year")) 年  \(model.season) \(model.number("day")) 日  \(model.time)", 19)
                text("当前区域", 21)
                todayRow("可收取", count: model.number("today.machines"), unit: "台机器", kind: 0)
                todayRow("可采收", count: model.number("today.crops"), unit: "株作物", kind: 1)
                todayRow("需浇水", count: model.number("today.dry"), unit: "格耕地", kind: 2)
            }.padding(16)
        }
        .background(SVBox(model: model, edge: 12, dialoguePaper: true))
    }
    private func todayRow(_ title: String, count: Int, unit: String, kind: Int) -> some View {
        let rows = (0..<max(0, model.number("today.count"))).filter { model.number("today.\($0).kind") == kind }
        return VStack(alignment: .leading, spacing: 5) {
            HStack {
                text(title, 23)
                Spacer(minLength: 4)
                text(model.number("today.ready") == 0 ? "读取中" : "\(count) \(unit)", 21)
            }
            ForEach(rows, id: \.self) { index in
                let key = "today.\(index)"
                let label = [model.text(key + ".source"), model.text(key + ".item")].filter { !$0.isEmpty }
                    .joined(separator: " · ")
                HStack {
                    text(label, 18)
                    Spacer(minLength: 3)
                    text("×\(model.number(key + ".count"))", 17)
                }
            }
        }.padding(.horizontal, 12).padding(.vertical, 8).frame(minHeight: 48)
            .background(SVBox(model: model, edge: 7))
    }
    private var sessionPage: some View {
        VStack(alignment: .leading, spacing: 18) {
            HStack { text("合作与存档", 27); Spacer(); smallButton("返回") { sessionOpen = false } }
            text(model.session.connection, 28)
            text(model.session.saving, 23)
            if model.session.saveError != 0 {
                text("请检查本机剩余空间和存储权限", 20)
                text("先前已提交的存档仍然保留", 20)
            }
            if model.session.networkError {
                text("检查本地网络权限与 Wi-Fi", 21)
                text("两端进入合作 / 本地交流", 20)
            } else if model.session.ended {
                if model.session.isHost {
                    text("合作 / 本地交流 / 主持", 22)
                    text("选择原存档重新主持", 20)
                    text("其他玩家再重新加入", 20)
                } else {
                    text("按 B 关闭原版断线提示", 20)
                    text("合作 / 本地交流 / 加入", 22)
                    text("选择原来的农场角色继续", 20)
                    smallButton("关闭提示 B") { model.press("b") }
                }
            } else {
                text("两端连接同一局域网", 21)
                text(model.session.isHost ? "房主切后台会关闭房间" : "切至后台后需重新加入", 19)
                text(model.session.isHost ? "离开前请先睡觉保存" : "农场在一天结束后由房主保存", 20)
            }
            Spacer(minLength: 0)
        }.padding(20).frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
    }
    private func liveMenuPage(_ presentation: StardewPanelPresentation) -> some View {
        let dialogue = presentation.page == StardewDuoModel.dialoguePage
        let label: String
        let hint: String
        switch presentation.page {
        case 3: (label, hint) = ("原版日历", "点按日期查看详情")
        case 4: (label, hint) = ("原版社交", "上下拖动浏览村民")
        case StardewDuoModel.fishingPage: (label, hint) = ("原版钓鱼", "按住抬起绿条，松开下落")
        case StardewDuoModel.dialoguePage: (label, hint) = ("游戏原版对话", "点按继续或回答")
        default: (label, hint) = ("游戏原版触屏菜单", "点按或拖动物品")
        }
        return ZStack {
            if let image = presentation.image {
                SVLiveMenu(model: model, panel: presentation, image: image)
                    .id(presentation.page)
                    .allowsHitTesting(model.panelInputReady)
                    .accessibilityElement(children: .ignore)
                    .accessibilityLabel(label)
                    .accessibilityValue(presentation.text("calendar.detail"))
                    .accessibilityHint(hint)
            } else {
                text(dialogue ? "正在显示对话" : "正在打开游戏界面", 23)
                    .padding(.top, dialogue ? 12 : 0)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: dialogue ? .top : .center)
            }
        }
    }
    private func smallButton(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            text(title, 18).padding(.horizontal, 10).frame(minHeight: 44)
                .background(SVBox(model: model, edge: 5)).contentShape(Rectangle())
        }.buttonStyle(.plain)
    }
    private var helpersPage: some View {
        VStack(spacing: 10) {
            HStack {
                text("农场辅助", 25); Spacer()
                smallButton(farmHelpers ? "查看常用" : "查看农场") { farmHelpers.toggle() }
            }
            LazyVGrid(columns: [GridItem(.flexible(), spacing: 8), GridItem(.flexible(), spacing: 8)], spacing: 8) {
                if farmHelpers {
                    helperRow("催熟本地图作物", hint: "田地与花盆立即长成") { model.action("helper_grow") }
                    helperRow("浇灌本地图耕地", hint: "田地与室内花盆") { model.action("helper_water") }
                    helperRow("领取资源包", hint: "木石、矿物与金属锭") { model.action("helper_resources") }
                    helperRow("全技能升一级", hint: "含升级与职业选择") { model.action("helper_skills") }
                    helperRow("村民十心好感", hint: "当前村民至少十颗心") { model.action("helper_friends") }
                } else {
                    helperRow("恢复生命与体力", hint: "恢复至当前上限") { model.action("helper_heal") }
                    helperRow("增加 10000 金", hint: "加入当前农场钱包") { model.action("helper_money") }
                    helperToggle("无限体力", key: "energy", action: "helper_energy")
                    helperToggle("锁定时间", key: "freeze", action: "helper_freeze")
                    helperToggle("快速行走", key: "speed", action: "helper_speed")
                }
            }
            if model.multiplayer {
                text("合作游戏中，农场辅助仅限单人模式", 18)
            } else if model.number("helper.busy") != 0 {
                text("正在处理 \(model.number("helper.done")) / \(model.number("helper.total"))", 18)
            } else if model.number("helper.result") != 0 {
                text(model.number("helper.result") == 1 ? "操作已完成" : model.number("helper.result") == 2 ? "当前没有可处理的对象" : "操作未完成，请重试", 18)
            } else { text("辅助默认关闭，可随时取消", 18) }
            Spacer(minLength: 0)
        }.padding(14)
    }
    private func helperRow(_ title: String, hint: String, singlePlayer: Bool = true, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            VStack(alignment: .leading, spacing: 5) { text(title, 21); text(hint, 15) }
                .frame(maxWidth: .infinity, alignment: .leading).padding(10).background(SVBox(model: model, edge: 6)).contentShape(Rectangle())
        }.buttonStyle(.plain).disabled(!model.ready || model.number("helper.busy") != 0 || (singlePlayer && model.multiplayer))
    }
    private func helperToggle(_ title: String, key: String, action: String) -> some View {
        helperRow(title, hint: model.number("helper." + key) == 0 ? "关闭  点击开启" : "开启  点击关闭") {
            model.action(action, model.number("helper." + key) == 0 ? 1 : 0)
        }
    }
    private var furniturePage: some View {
        SVFurniturePage(model: model)
    }
    private var skillsPage: some View {
        VStack(spacing: 10) {
            HStack { text("技能", 26); Spacer() }
            ForEach(0..<5, id: \.self) { i in
                HStack(spacing: 8) {
                    skillIcon(i).frame(width: 30, height: 30)
                    text(["耕种", "采矿", "采集", "钓鱼", "战斗"][i], 22).frame(minWidth: 40)
                    HStack(spacing: 3) {
                        ForEach(0..<10, id: \.self) { level in
                            Rectangle().fill(level < model.number("skill.\(i)") ? Color(red: 236/255, green: 139/255, blue: 35/255) : Color(red: 205/255, green: 157/255, blue: 98/255))
                                .frame(height: level == 4 || level == 9 ? 22 : 16)
                                .overlay(Rectangle().strokeBorder(svWood.opacity(0.7), lineWidth: 1))
                        }
                    }
                    text("\(model.number("skill.\(i)"))", 23).frame(minWidth: 18)
                }
            }
            Spacer(minLength: 0)
            if model.ready { meters }
        }.padding(16).background(SVBox(model: model, edge: 12, dialoguePaper: true))
    }
    @ViewBuilder private func skillIcon(_ i: Int) -> some View {
        if i == 1 {
            let columns = max(1, (model.images["tools"]?.width ?? 336) / 16)
            SVSprite(model: model, sheet: "tools", rect: CGRect(x: 131 % columns * 16, y: 131 / columns * 16, width: 16, height: 16))
        } else if i == 4 {
            SVSprite(model: model, sheet: "weapons", rect: CGRect(x: 0, y: 0, width: 16, height: 16))
        } else {
            let index = [24, 0, 92, 128, 0][i]
            let columns = max(1, (model.images["objects"]?.width ?? 384) / 16)
            SVSprite(model: model, sheet: "objects", rect: CGRect(x: index % columns * 16, y: index / columns * 16, width: 16, height: 16))
        }
    }
    private var meters: some View {
        VStack(spacing: 5) {
            meter("体力", value: model.number("energy"), maximum: model.number("maxEnergy"), color: Color(red: 119/255, green: 184/255, blue: 36/255))
            meter("生命", value: model.number("health"), maximum: model.number("maxHealth"), color: Color(red: 220/255, green: 70/255, blue: 38/255))
        }
    }
    private func meter(_ title: String, value: Int, maximum: Int, color: Color) -> some View {
        HStack(spacing: 8) {
            text(title, 18).frame(minWidth: 30)
            GeometryReader { g in
                ZStack(alignment: .leading) {
                    Rectangle().fill(Color(red: 100/255, green: 64/255, blue: 35/255))
                    Rectangle().fill(color).frame(width: max(0, g.size.width - 4) * min(1, max(0, Double(value) / Double(max(1, maximum))))).padding(2)
                    Rectangle().strokeBorder(svWood, lineWidth: 1)
                    Rectangle().fill(Color.white.opacity(0.25)).frame(height: 2).offset(y: -3)
                }
            }.frame(height: 11)
            text("\(value)/\(maximum)", 20).frame(minWidth: 69, alignment: .trailing)
        }
    }

}

private struct SVWorkbenchButton: View {
    @ObservedObject var model: StardewDuoModel
    @Environment(\.isEnabled) private var enabled
    let title: String
    var selected = false
    var height: CGFloat = 40
    var emphasized = false
    var glyph: SVGlyph? = nil
    var action: () -> Void

    var body: some View {
        Button(action: action) {
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 6) {
                    if let glyph { SVPixelIcon(model: model, glyph: glyph).frame(width: 19, height: 19) }
                    SVText(model: model, value: title, height: height >= 44 ? 23 : 19)
                }.fixedSize(horizontal: true, vertical: false)
                Text(title).font(.system(size: 12, weight: .medium)).lineLimit(1).minimumScaleFactor(0.75)
            }
            .opacity(enabled ? 1 : 0.52)
            .padding(.horizontal, 5)
            .frame(maxWidth: .infinity, minHeight: height)
            .background(SVBox(model: model, edge: 6,
                              fill: !enabled ? svQuiet : selected || emphasized ? svHoney : svCream)
                .opacity(enabled ? 1 : 0.62))
            .overlay(alignment: .bottom) {
                if selected {
                    Rectangle().fill(svWood).frame(height: 2).padding(.horizontal, 8).padding(.bottom, 5)
                }
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(SVPressFeedback())
        .accessibilityLabel(title)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }
}

private struct SVWorkbenchRows: View {
    @ObservedObject var model: StardewDuoModel
    let row: Int
    let count: Int
    var compact = false
    var height: CGFloat? = nil
    var track: ((Int, CGRect) -> Void)? = nil
    var select: (Int) -> Void

    var body: some View {
        HStack(spacing: 4) {
            ForEach(0..<max(3, count), id: \.self) { index in
                SVWorkbenchButton(model: model, title: compact ? "\(index + 1)" : "第 \(index + 1) 排",
                                  selected: index == row, height: height ?? (compact ? 30 : 36)) { select(index) }
                    .disabled(index >= count)
                    .accessibilityLabel(index < count ? "第 \(index + 1) 排" : "第 \(index + 1) 排未解锁")
                    .onGeometryChange(for: CGRect.self) { $0.frame(in: .named("stardewBag")) } action: {
                        track?(index, $0)
                    }
            }
        }
    }
}

private struct SVWorkbenchGrid: View {
    @ObservedObject var model: StardewDuoModel
    let panel: StardewPanelPresentation
    var chest = false
    let indices: Range<Int>
    let columns: Int
    let edge: CGFloat
    var focused: Int? = nil
    var highlight: (Int) -> Bool = { _ in false }
    var dropSlot: Int? = nil
    var dragSlot: Int? = nil
    var track: ((Int, CGRect) -> Void)? = nil
    var drag: ((Int, DragGesture.Value, Bool) -> Void)? = nil
    var label: (Int) -> String
    var tap: (Int) -> Void

    var body: some View {
        LazyVGrid(columns: Array(repeating: GridItem(.fixed(edge), spacing: 3), count: columns), spacing: 3) {
            ForEach(indices, id: \.self) { index in
                Button { tap(index) } label: {
                    cell(index).frame(width: edge, height: edge).contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .opacity(dragSlot == index ? 0.55 : 1)
                .onGeometryChange(for: CGRect.self) { $0.frame(in: .named("stardewBag")) } action: {
                    track?(index, $0)
                }
                .highPriorityGesture(DragGesture(minimumDistance: 9, coordinateSpace: .named("stardewBag"))
                    .onChanged { drag?(index, $0, false) }.onEnded { drag?(index, $0, true) },
                    including: drag != nil && panel.number("bag.item.\(index).count") > 0 ? .all : .none)
                .accessibilityLabel(label(index))
                .accessibilityAddTraits(focused == index ? .isSelected : [])
            }
        }
    }

    private func cell(_ index: Int) -> some View {
        let key = (chest ? "chest" : "bag") + ".item.\(index)"
        let count = panel.number(key + ".count"), quality = panel.number(key + ".quality")
        return ZStack {
            if model.images["menu"] != nil {
                SVSprite(model: model, sheet: "menu", rect: CGRect(x: 0, y: 256, width: 64, height: 64))
                    .saturation(0.88).opacity(count > 0 ? 1 : 0.55)
            } else {
                SVBox(model: model, edge: min(5, edge / 9), fill: svPaper).opacity(count > 0 ? 1 : 0.55)
            }
            if count > 0, let pixels = panel.itemPixels(index, chest: chest) {
                Image(decorative: pixels, scale: 1).resizable().interpolation(.none)
                    .frame(width: edge * 0.86, height: edge * 0.86)
            }
            if dropSlot == index {
                Rectangle().strokeBorder(svHoney, lineWidth: 3).padding(2).allowsHitTesting(false)
            } else if focused == index {
                if model.images["menu"] != nil {
                    SVSprite(model: model, sheet: "menu", rect: CGRect(x: 0, y: 896, width: 64, height: 64))
                        .padding(1).allowsHitTesting(false)
                } else {
                    Rectangle().strokeBorder(svRed, lineWidth: 3).padding(1).allowsHitTesting(false)
                }
            } else if highlight(index) {
                Rectangle().strokeBorder(svHoney, lineWidth: 3).padding(2).allowsHitTesting(false)
            }
        }
        .overlay(alignment: .bottom) {
            HStack(spacing: 1) {
                if quality > 0 {
                    let source = quality == 4 ? CGRect(x: 346, y: 392, width: 8, height: 8) :
                        CGRect(x: 338 + (quality == 2 ? 8 : 0), y: 400, width: 8, height: 8)
                    SVSprite(model: model, sheet: "cursors", rect: source)
                        .frame(width: min(13, edge * 0.21), height: min(13, edge * 0.21))
                }
                Spacer(minLength: 0)
                if count > 1 {
                    SVText(model: model, value: String(count), height: min(17, edge * 0.28))
                        .environment(\.stardewTextScale, 1)
                        .padding(.horizontal, 3).background(svCream.opacity(0.90))
                }
            }.padding(.horizontal, max(3, edge * 0.085)).padding(.bottom, max(3, edge * 0.065))
                .accessibilityHidden(true)
        }
    }
}

private struct SVBackpackWorkbench: View {
    @ObservedObject var model: StardewDuoModel
    let openWiki: (StardewWikiReference) -> Void
    @State private var browsingRow: Int?
    @State private var focusedSlot: Int?
    @State private var flashID = 0
    @State private var receiptID = 0
    @State private var slotRects: [Int: CGRect] = [:]
    @State private var rowRects: [Int: CGRect] = [:]
    @State private var drag: BagDrag?
    private struct BagDrag {
        let source: Int
        let revision: Int64
        let image: CGImage?
        var point: CGPoint
    }
    private var activeSlot: Int { min(model.slots - 1, max(0, model.number("selected"))) }
    private var row: Int { min(model.slots / 12 - 1, browsingRow ?? activeSlot / 12) }
    private var slot: Int {
        if let focusedSlot, focusedSlot / 12 == row { return focusedSlot }
        return activeSlot / 12 == row ? activeSlot : row * 12
    }
    private var occupied: Int {
        (0..<model.slots).reduce(0) { $0 + (itemCount($1) == 0 ? 0 : 1) }
    }
    private var item: String { count == 0 ? "空格" : model.itemName(slot) }
    private var count: Int { itemCount(slot) }
    private var canMerge: Bool { model.backpack.number("bag.item.\(slot).mergeable") != 0 }
    private func itemCount(_ index: Int) -> Int { model.backpack.number("bag.item.\(index).count") }
    private var receipt: String {
        let amount = model.backpack.number("bag.feedback.amount")
        switch model.backpack.number("bag.feedback.action") {
        case 1: return amount > 0 ? "拆出 \(amount) 个" : "没有可拆的堆叠"
        case 2: return amount > 0 ? "已合并 \(amount) 个" : "没有可合并的堆叠"
        case 3: return amount > 0 ? "背包已整理" : "背包已经整齐"
        case 5: return amount > 0 ? "已合并 \(amount) 个" : "已调整位置"
        default: return ""
        }
    }

    var body: some View {
        GeometryReader { geo in
            if model.ready && model.backpack.image != nil {
                let event = model.backpack.number("bag.feedback.id")
                let compact = geo.size.width < 275 || geo.size.height < 350
                let width = max(1, geo.size.width - 20)
                let columns = width < 264 ? 4 : 6
                let gridRows = CGFloat(12 / columns)
                let rowHeight: CGFloat = compact ? 32 : 36
                let headerHeight: CGFloat = compact ? 28 : 34
                let detailHeight: CGFloat = compact ? 38 : 46
                let actionHeight: CGFloat = compact ? 36 : 42
                let gap: CGFloat = compact ? 5 : 7
                let fullEdge = max(1, floor((width - 12 - CGFloat(columns - 1) * 3) / CGFloat(columns)))
                // Only the grid scrolls on short displays. Row tabs, item
                // feedback and actions keep their place under the thumb.
                let room = max(1, geo.size.height - 20 - 4 * gap - headerHeight - rowHeight
                                - detailHeight - 18 - 2 * actionHeight - 6)
                let gridGaps = (gridRows - 1) * 3
                let fitEdge = floor((room - gridGaps) / gridRows)
                let edge = min(fullEdge, max(min(39, fullEdge), fitEdge))
                let gridHeight = min(room, gridRows * edge + gridGaps)
                VStack(spacing: gap) {
                    heading(width: width).frame(height: headerHeight)
                    SVWorkbenchRows(model: model, row: row, count: model.slots / 12, height: rowHeight,
                                    track: { rowRects[$0] = $1 }) { index in
                        drag = nil
                        browsingRow = index == activeSlot / 12 ? nil : index
                        focusedSlot = nil
                    }
                    VStack(spacing: 6) {
                        ScrollViewReader { scroll in
                            ScrollView(.vertical) {
                                itemGrid(columns: columns, edge: edge, event: event)
                                    .frame(maxWidth: .infinity)
                            }.scrollBounceBehavior(.basedOnSize)
                                .onChange(of: row) { _, _ in scroll.scrollTo(slot) }
                                .onChange(of: activeSlot) { _, selected in
                                    if browsingRow == nil { scroll.scrollTo(selected) }
                                }
                        }.frame(height: gridHeight)
                        itemDetails(width: width - 12, event: event).frame(height: detailHeight)
                    }.padding(6).background(SVBox(model: model, edge: 7, fill: svTray))
                    Spacer(minLength: 0)
                    VStack(spacing: 6) {
                        HStack(spacing: 5) {
                            SVWorkbenchButton(model: model, title: "拆半", height: actionHeight) { model.bagWork("split", slot: slot) }
                                .disabled(count < 2 || occupied == model.slots)
                            SVWorkbenchButton(model: model, title: compact ? "合并" : "合并同类", height: actionHeight) {
                                model.bagWork("merge", slot: slot)
                            }.disabled(!canMerge)
                            SVWorkbenchButton(model: model, title: "整理", height: actionHeight, emphasized: true) {
                                model.bagWork("organize", slot: slot)
                            }.disabled(occupied == 0)
                        }
                        HStack(spacing: 5) {
                            SVWorkbenchButton(model: model, title: "制作", height: actionHeight) {
                                model.selectPage(StardewDuoModel.quickCraftPage)
                            }
                            SVWorkbenchButton(model: model, title: "查百科", height: actionHeight) {
                                let id = model.backpack.text("bag.item.\(slot).id")
                                openWiki(StardewWikiReference(id: id.isEmpty ? nil : id, title: item))
                            }.disabled(count == 0 || !model.panelInputReady)
                            let machines = model.number("today.machines")
                            let crops = model.number("today.crops")
                            let dry = model.number("today.dry")
                            if model.number("today.ready") != 0 && (machines > 0 || crops > 0 || dry > 0) {
                                let title = machines > 0 ? "可收取 · \(machines) 台机器" :
                                    crops > 0 ? "可采收 · \(crops) 株作物" : "需浇水 · \(dry) 格耕地"
                                SVWorkbenchButton(model: model, title: title, height: actionHeight) {
                                    model.selectPage(StardewDuoModel.todayPage)
                                }
                            }
                        }
                    }
                }
                .padding(10)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .background(SVBox(model: model, edge: 12, dialoguePaper: true))
                .overlay(alignment: .topLeading) {
                    if let drag, let image = drag.image {
                        Image(decorative: image, scale: 1).resizable().interpolation(.none)
                            .frame(width: edge, height: edge)
                            .background(SVBox(model: model, edge: 5, fill: svPaper).opacity(0.94))
                            .position(drag.point).allowsHitTesting(false).accessibilityHidden(true)
                    }
                }
                .coordinateSpace(name: "stardewBag")
                .onChange(of: model.backpack.revision) { _, revision in
                    if drag?.revision != revision { drag = nil }
                }
                .onChange(of: activeSlot) { _, selected in
                    if browsingRow == nil || browsingRow == selected / 12 {
                        browsingRow = nil; focusedSlot = nil
                    }
                }
                .task(id: event) {
                    flashID = event
                    receiptID = event
                    guard event > 0 else { return }
                    do {
                        try await Task.sleep(for: .milliseconds(650))
                        flashID = 0
                        try await Task.sleep(for: .seconds(2))
                        receiptID = 0
                    } catch {}
                }
            } else {
                SVText(model: model, value: model.ready ? "正在读取背包" : "载入农场后显示背包", height: 23)
                    .padding(.horizontal, 18).padding(.vertical, 12).background(SVBox(model: model, edge: 8))
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
    }

    private func heading(width: CGFloat) -> some View {
        HStack(spacing: 6) {
            SVPixelIcon(model: model, glyph: .bag).frame(width: 28, height: 28)
            SVText(model: model, value: "随身背包", height: 24, fitWidth: max(1, width * 0.52 - 26))
            Spacer(minLength: 2)
            SVText(model: model, value: "\(occupied) / \(model.slots)", height: 17, fitWidth: min(72, width * 0.23))
                .padding(.horizontal, 7).frame(height: 25)
                .background(SVBox(model: model, edge: 4, fill: svCream))
                .accessibilityLabel("已使用 \(occupied) 个格子，共 \(model.slots) 个")
        }.padding(.horizontal, 2)
    }

    private func itemGrid(columns: Int, edge: CGFloat, event: Int) -> some View {
        SVWorkbenchGrid(model: model, panel: model.backpack,
                        indices: (row * 12)..<(row * 12 + 12), columns: columns, edge: edge,
                        focused: slot,
                        highlight: { event > 0 && flashID == event && model.backpack.number("bag.feedback.\($0)") != 0 },
                        dropSlot: drag.flatMap { destination(at: $0.point) }, dragSlot: drag?.source,
                        track: { slotRects[$0] = $1 }, drag: handleDrag) { index in
            let name = model.itemName(index)
            return itemCount(index) == 0 || name.isEmpty ? "空格 \(index + 1)" : name
        } tap: { index in
            guard model.panelInputReady, drag == nil else { return }
            focusedSlot = index
            model.selectSlot(index)
        }
    }

    private func destination(at point: CGPoint) -> Int? {
        if let target = (row * 12 ..< row * 12 + 12).first(where: { slotRects[$0]?.contains(point) == true }) {
            return target
        }
        if let other = (0..<model.slots / 12).first(where: { $0 != row && rowRects[$0]?.contains(point) == true }) {
            return (other * 12 ..< other * 12 + 12).first(where: { itemCount($0) == 0 })
        }
        return nil
    }

    private func handleDrag(_ source: Int, _ value: DragGesture.Value, _ ended: Bool) {
        if ended {
            defer { drag = nil }
            guard let drag, drag.source == source, drag.revision == model.backpack.revision,
                  let target = destination(at: value.location), target != source else { return }
            model.moveBag(from: source, to: target, revision: drag.revision)
            if target / 12 != row { browsingRow = target / 12 }
            focusedSlot = target
        } else if model.panelInputReady, itemCount(source) > 0 {
            if drag == nil {
                drag = BagDrag(source: source, revision: model.backpack.revision,
                               image: model.backpack.itemPixels(source, chest: false), point: value.location)
            } else if drag?.source == source { drag?.point = value.location }
        }
    }

    private func itemDetails(width: CGFloat, event: Int) -> some View {
        let quantity = count > 1 ? min(66, width * 0.23) : 0
        let held = count > 0 && slot == activeSlot
        let labelWidth = max(1, width - 20 - quantity - (held ? 45 : 0))
        return HStack(spacing: 4) {
            VStack(alignment: .leading, spacing: 0) {
                SVText(model: model, value: item, height: 22, fitWidth: labelWidth)
                if event > 0 && receiptID == event {
                    SVText(model: model, value: receipt, height: 13, fitWidth: labelWidth)
                }
            }.frame(maxWidth: .infinity, alignment: .leading)
            if count > 1 { SVText(model: model, value: "×\(count)", height: 20, fitWidth: quantity) }
            if held {
                SVText(model: model, value: "手持", height: 14, fitWidth: 34)
                    .padding(.horizontal, 5).padding(.vertical, 2)
                    .background(svHoney)
            }
        }.padding(.horizontal, 8).frame(maxHeight: .infinity)
            .background(SVBox(model: model, edge: 5, fill: svCream))
    }
}

private struct SVValleyMap: View {
    @ObservedObject var model: StardewDuoModel
    @State private var overview = true

    private func origin(view: CGFloat, map: CGFloat, player: CGFloat) -> CGFloat {
        if map <= view { return (view - map) / 2 }
        return max(view - map, min(0, view / 2 - player))
    }

    var body: some View {
        let winter = model.number("season") == 3
        let map = winter && model.images["map-winter"] != nil ? "map-winter" : "map"
        let player = model.mapPosition.point
        let place = model.mapPosition.place
        VStack(spacing: 4) {
            GeometryReader { geo in
                let viewport = geo.size
                let xScale = viewport.width / 300, yScale = viewport.height / 180
                let scale = overview ? min(xScale, yScale) : max(xScale, yScale)
                let width = 300 * scale, height = 180 * scale
                // Stock positions use the original 4x map coordinates.
                let playerX = player.map { $0.x * scale / 4 } ?? width / 2
                let playerY = player.map { $0.y * scale / 4 } ?? height / 2
                let x = origin(view: viewport.width, map: width, player: playerX)
                let y = origin(view: viewport.height, map: height, player: playerY)
                let faceSize = min(50, max(22, 20 * scale))
                ZStack(alignment: .topLeading) {
                    SVSprite(model: model, sheet: map, rect: CGRect(x: 0, y: 0, width: 300, height: 180))
                        .frame(width: width, height: height)
                        .position(x: x + width / 2, y: y + height / 2)
                        .accessibilityHidden(true)
                    if player != nil, model.panel.page == StardewDuoModel.mapPage, let face = model.panel.image {
                        Image(decorative: face, scale: 1).resizable().interpolation(.none)
                            .frame(width: faceSize, height: faceSize)
                            .position(x: x + playerX, y: y + playerY)
                            .accessibilityElement(children: .ignore).accessibilityLabel("当前位置")
                    }
                }
                .frame(width: viewport.width, height: viewport.height)
                .clipped()
                .background(svPaper)
                .overlay(Rectangle().strokeBorder(svWood, lineWidth: 1).allowsHitTesting(false))
                .allowsHitTesting(false)
            }
            HStack(spacing: 6) {
                SVPixelIcon(model: model, glyph: .map).frame(width: 17, height: 17)
                SVText(model: model, value: place.isEmpty ? "星露谷地图" : place, height: 19)
                Spacer(minLength: 2)
                SVWorkbenchButton(model: model, title: overview ? "放大" : "全图", height: 33) {
                    overview.toggle()
                }.frame(width: 68)
            }.padding(.leading, 5)
        }.padding(5).background(SVBox(model: model, edge: 7, dialoguePaper: true))
            .task(id: winter) { if winter { model.requestImage("map-winter") } }
    }
}

private struct SVNotebookPanel: View {
    @ObservedObject var model: StardewDuoModel
    let width: CGFloat
    let openWiki: (StardewWikiReference) -> Void
    @State private var selection: Int?
    private var count: Int { min(128, max(0, model.number("notebook.count"))) }
    private var loading: Bool { model.number("notebook.ready") == 0 }

    var body: some View {
        VStack(alignment: .leading, spacing: 9) {
            switch model.page {
            case 3: calendar
            case 4: people
            default: quests
            }
        }
        .padding(12)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background(SVBox(model: model, edge: 12, dialoguePaper: true))
    }
    private func text(_ value: String, _ height: CGFloat = 23) -> some View {
        SVText(model: model, value: value, height: height)
    }
    private func wrap(_ value: String) -> some View {
        Text(verbatim: value.replacingOccurrences(of: "^", with: "\n"))
            .font(.system(size: 16, weight: .medium))
            .fixedSize(horizontal: false, vertical: true)
            .frame(maxWidth: .infinity, alignment: .leading)
    }
    private func name(_ i: Int) -> String { model.text("notebook.\(i).name") }
    private func detail(_ i: Int) -> String { model.text("notebook.\(i).detail") }
    private var calendar: some View {
        let today = min(27, max(0, model.number("day") - 1))
        let selected = selection ?? today
        let panel = model.panel
        let crop = panel.rect("ui.crop")
        return VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 6) {
                SVPixelIcon(model: model, glyph: .calendar).frame(width: 24, height: 24)
                VStack(alignment: .leading, spacing: 1) {
                    text("日历", 23)
                    text("第 \(model.number("year")) 年 · \(model.season)季", 16)
                }
                Spacer(minLength: 4)
                SVWorkbenchButton(model: model, title: "今日待办", height: 36) {
                    model.selectPage(StardewDuoModel.todayPage)
                }.frame(width: 102)
            }
            GeometryReader { geo in
                if panel.page == 3, let board = panel.image?.cropping(to: crop), !crop.isEmpty {
                    let scale = min(geo.size.width / crop.width, geo.size.height / crop.height)
                    let width = crop.width * scale, height = crop.height * scale
                    ZStack(alignment: .topLeading) {
                        Image(decorative: board, scale: 1).resizable().interpolation(.none)
                            .frame(width: width, height: height).accessibilityHidden(true)
                        ForEach(0..<28, id: \.self) { day in
                            let hit = panel.rect("notebook.\(day)")
                            if !hit.isEmpty {
                                Button { selection = day } label: {
                                    Rectangle().fill(day == selected ? svHoney.opacity(0.2) : .clear)
                                        .overlay { if day == selected {
                                            Rectangle().strokeBorder(svRed, lineWidth: max(2, 4 * scale))
                                        } }.contentShape(Rectangle())
                                }.buttonStyle(.plain)
                                    .frame(width: hit.width * scale, height: hit.height * scale)
                                    .position(x: (hit.midX - crop.minX) * scale, y: (hit.midY - crop.minY) * scale)
                                    .accessibilityLabel("\(model.season)季 \(day + 1) 日" + (day == today ? "，今天" : ""))
                                    .accessibilityAddTraits(day == selected ? .isSelected : [])
                            }
                        }
                    }.frame(width: width, height: height).clipped()
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else {
                    text("正在读取日历", 21).frame(maxWidth: .infinity, maxHeight: .infinity)
                }
            }
            VStack(alignment: .leading, spacing: 1) {
                text("\(model.season)季 \(selected + 1) 日", 21)
                ScrollView(.vertical) {
                    wrap(loading ? "正在读取日历" : detail(selected).isEmpty ? "没有安排" : detail(selected))
                }.scrollBounceBehavior(.basedOnSize)
            }.padding(8).frame(height: 76).frame(maxWidth: .infinity, alignment: .leading)
                .background(SVBox(model: model, edge: 6, fill: svCream))
        }
    }
    private var quests: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 7) {
                SVPixelIcon(model: model, glyph: .quest).frame(width: 26, height: 26)
                text("任务日志", 26)
                Spacer(minLength: 4)
                if !loading { text("\(count) 项", 18) }
            }.padding(.horizontal, 9).frame(minHeight: 40)
                .background(SVBox(model: model, edge: 6, fill: svHoney))
            if count == 0 {
                text(loading ? "正在读取任务" : "当前没有任务", 21)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                ScrollView(.vertical) {
                    LazyVStack(spacing: 6) {
                        ForEach(0..<count, id: \.self) { questRow($0) }
                    }
                }.scrollBounceBehavior(.basedOnSize)
            }
        }
    }
    private func questRow(_ i: Int) -> some View {
        let opened = selection == i
        let kind = model.number("notebook.\(i).kind")
        let days = model.number("notebook.\(i).level")
        let objective = model.text("notebook.\(i).objective")
        return VStack(alignment: .leading, spacing: 7) {
            Button { selection = opened ? nil : i } label: {
                HStack(spacing: 7) {
                    if kind != 0 {
                        // The two status marks used by the original QuestLog.
                        SVSprite(model: model, sheet: "cursors",
                                 rect: CGRect(x: kind == 2 ? 341 : 317, y: 410, width: 23, height: 9))
                            .frame(width: 27, height: 13)
                    }
                    ViewThatFits(in: .horizontal) {
                        text(name(i), 21)
                        Text(verbatim: name(i)).font(.system(size: 17, weight: .semibold)).lineLimit(2)
                    }
                    Spacer(minLength: 3)
                    if days > 0 { text("余 \(days) 天", 16) }
                    SVPixelIcon(model: model, glyph: .forward).frame(width: 13, height: 13)
                        .rotationEffect(.degrees(opened ? 90 : 0))
                }.frame(minHeight: 34).contentShape(Rectangle())
            }.buttonStyle(.plain).accessibilityLabel(name(i))
                .accessibilityValue(kind == 2 ? "已完成" : kind == 1 ? "新任务" : "")
                .accessibilityAddTraits(opened ? .isSelected : [])
            if opened {
                Rectangle().fill(svWood.opacity(0.55)).frame(height: 1)
                let description = detail(i)
                if !description.isEmpty { wrap(description) }
                if !objective.isEmpty && objective != description {
                    questObjective(objective)
                }
            }
        }.padding(.horizontal, 9).padding(.vertical, 6)
            .background(SVBox(model: model, edge: 6, dialoguePaper: opened))
    }
    private func questObjective(_ value: String) -> some View {
        // Match the row's 9pt and the notebook's 12pt horizontal insets.
        SVGameTextBlock(model: model, value: value, width: max(1, width - 42),
                        size: min(22, max(18, width / 22)), tint: svQuestBlue)
    }
    private var people: some View {
        let met = (0..<count).filter { model.number("notebook.\($0).kind") != 0 }.count
        return VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 6) {
                SVPixelIcon(model: model, glyph: .social).frame(width: 24, height: 24)
                text("社交", 26)
                Spacer()
                if !loading { text("已认识 \(met) / \(count)", 18) }
            }
            if count == 0 {
                text(loading ? "正在读取村民" : "还没有认识村民", 21).padding(.vertical, 12)
            } else {
                ScrollView(.vertical) {
                    LazyVStack(spacing: 0) {
                        ForEach(0..<count, id: \.self) { index in
                            personRow(index)
                            if index + 1 < count {
                                Rectangle().fill(svWood.opacity(0.42)).frame(height: 1).padding(.horizontal, 8)
                            }
                        }
                    }
                }.scrollBounceBehavior(.basedOnSize)
                    .padding(5).background(SVBox(model: model, edge: 7, fill: svTray))
            }
        }
    }

    private func personRow(_ index: Int) -> some View {
        let key = "notebook.\(index)."
        let known = model.number(key + "kind") != 0
        let level = model.number(key + "level")
        let locked = model.number(key + "lockedHearts") != 0
        let gifts = model.number(key + "gifts")
        let talked = model.number(key + "talked") != 0
        let sprite = model.text(key + "sprite")
        let row = HStack(spacing: 8) {
            ZStack {
                SVBox(model: model, edge: 5, fill: svCream)
                if known && !sprite.isEmpty, model.images["villager/" + sprite] != nil {
                    SVSprite(model: model, sheet: "villager/" + sprite, rect: CGRect(x: 0, y: 0, width: 16, height: 24))
                        .frame(width: 30, height: 43)
                } else { text("?", 24) }
            }.frame(width: 42, height: 50).accessibilityHidden(true)
                .task(id: sprite) { if known && !sprite.isEmpty { model.requestImage("villager/" + sprite) } }
            VStack(alignment: .leading, spacing: 4) {
                text(name(index), 23)
                if known {
                    HStack(spacing: 2) {
                        ForEach(0..<max(10, level), id: \.self) { heart in
                            SVSprite(model: model, sheet: "cursors",
                                     rect: CGRect(x: heart < level ? 211 : 218, y: 428, width: 7, height: 6))
                                .aspectRatio(7 / 6, contentMode: .fit)
                                .opacity(locked && heart >= 8 ? 0.37 : 1)
                        }
                    }.frame(maxWidth: 225, maxHeight: 15).accessibilityHidden(true)
                }
            }.frame(maxWidth: .infinity, alignment: .leading)
            if known {
                VStack(alignment: .trailing, spacing: 2) {
                    HStack(spacing: 3) {
                        ForEach(0..<2) { gift in
                            SVSprite(model: model, sheet: "cursors",
                                     rect: CGRect(x: gift < gifts ? 236 : 227, y: 425, width: 9, height: 9))
                                .frame(width: 13, height: 13)
                        }
                    }
                    text(talked ? "已交谈" : "未交谈", 13)
                }.frame(width: 48).accessibilityHidden(true)
            }
            if known && !sprite.isEmpty {
                SVPixelIcon(model: model, glyph: .forward).frame(width: 14, height: 14)
                    .accessibilityHidden(true)
            }
        }.padding(.vertical, 5).padding(.horizontal, 7)
            .opacity(known ? 1 : 0.7)
        let status = "\(level) 心，本周已送礼 \(gifts) 次，" + (talked ? "今天已交谈" : "今天未交谈")
        return Group {
            if known && !sprite.isEmpty {
                Button {
                    openWiki(StardewWikiReference(id: "npc:" + sprite, title: name(index)))
                } label: {
                    row.contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel("\(name(index))，查百科")
                .accessibilityValue(status)
            } else {
                row.accessibilityElement(children: .ignore)
                    .accessibilityLabel(known ? "\(name(index))，" + status : "未认识的村民")
            }
        }
    }

}

private struct SVWikiPage: View {
    let model: StardewDuoModel
    let store: StardewWikiStore
    let covered: Bool
    let close: () -> Void
    @FocusState private var searching: Bool
    @State private var reference: StardewWikiReference?
    @State private var history: [BookVisit] = []
    @State private var section = BookSection.overview
    @State private var query = ""
    @State private var category: StardewWikiCategory?
    @State private var season: Int?
    @State private var weather: StardewWikiWeather = .any
    @State private var time = FishTime.any
    @State private var matchNow = false

    private struct BookVisit {
        let reference: StardewWikiReference
        let section: BookSection
    }

    private enum BookSection: String, CaseIterable {
        case overview = "概览"
        case sources = "来源"
        case uses = "用途"
        case recipes = "配方"
        case quests = "任务"

        func title(for entry: StardewWikiEntry) -> String {
            switch (self, entry.category) {
            case (.uses, .quest): return "物品"
            case (.quests, .quest): return "后续"
            default: return rawValue
            }
        }
    }

    private enum FishTime: String, CaseIterable {
        case any = "全天"
        case morning = "上午"
        case afternoon = "下午"
        case night = "夜间"

        var hours: Range<Int>? {
            switch self {
            case .any: return nil
            case .morning: return 600..<1200
            case .afternoon: return 1200..<1800
            case .night: return 1800..<2600
            }
        }
    }

    init(model: StardewDuoModel, store: StardewWikiStore, start: StardewWikiReference, covered: Bool, close: @escaping () -> Void) {
        self.model = model
        self.store = store
        self.covered = covered
        self.close = close
        _reference = State(initialValue: start.title.isEmpty ? nil : start)
        if let entry = store.catalog?.entry(start) {
            _section = State(initialValue: Self.firstSection(entry))
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 7) {
                SVPixelIcon(model: model, glyph: .quest).frame(width: 24, height: 24)
                SVText(model: model, value: "百科", height: 26)
                Spacer(minLength: 2)
                if reference != nil {
                    button(history.isEmpty ? "索引" : "返回", width: 58) { back() }
                }
                button("关闭", width: 58, action: close)
            }
            if let reference {
                article(reference)
            } else {
                index
            }
        }
        .padding(10)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background(SVBox(model: model, edge: 12, dialoguePaper: true))
        .onChange(of: covered) { _, value in if value { searching = false } }
    }

    private var index: some View {
        VStack(alignment: .leading, spacing: 8) {
            TextField("搜索物品、村民、鱼、任务", text: $query)
                .font(.system(size: 18, weight: .medium)).tint(svWood)
                .textInputAutocapitalization(.never).autocorrectionDisabled()
                .submitLabel(.search).focused($searching).onSubmit { searching = false }
                .padding(.horizontal, 10).frame(height: 38)
                .background(SVBox(model: model, edge: 5, fill: svCream))
                .accessibilityLabel("搜索百科")
            if let catalog = store.catalog {
                HStack(spacing: 4) {
                    categoryButton(nil)
                    ForEach(StardewWikiCategory.allCases, id: \.self) { categoryButton($0) }
                }
                if category == .fish { fishFilters }
                let entries = catalog.search(query, category: category).filter {
                    category != .fish || !filteredFish || !matchingCatches($0).isEmpty
                }
                ScrollView(.vertical) {
                    LazyVStack(spacing: 4) {
                        if entries.isEmpty { message("没有符合条件的离线条目") }
                        ForEach(entries) { entry in
                            Button { open(entry) } label: {
                                HStack(spacing: 8) {
                                    entryIcon(entry, size: 24)
                                    SVText(model: model, value: entry.name, height: 22, fitWidth: 230)
                                    Spacer(minLength: 2)
                                    SVText(model: model, value: entry.category.title, height: 15)
                                    SVPixelIcon(model: model, glyph: .forward).frame(width: 12, height: 12)
                                }.padding(.horizontal, 8).frame(minHeight: 38)
                                    .background(SVBox(model: model, edge: 5, fill: svCream))
                                    .contentShape(Rectangle())
                            }.buttonStyle(SVPressFeedback()).accessibilityLabel(entry.name)
                        }
                    }
                }.scrollDismissesKeyboard(.interactively).scrollBounceBehavior(.basedOnSize)
            } else {
                message("更新包里的百科资料暂不可用。")
                Spacer(minLength: 0)
            }
        }
    }

    private static func firstSection(_ entry: StardewWikiEntry) -> BookSection {
        entry.category == .item && !(entry.sources ?? []).isEmpty ? .sources : .overview
    }

    private func open(_ entry: StardewWikiEntry) {
        guard reference?.id != entry.id else { return }
        searching = false
        if let reference { history.append(BookVisit(reference: reference, section: section)) }
        reference = StardewWikiReference(id: entry.id, title: entry.name)
        section = Self.firstSection(entry)
    }

    private func back() {
        let previous = history.popLast()
        reference = previous?.reference
        section = previous?.section ?? .overview
    }

    private var filteredFish: Bool { matchNow || season != nil || weather != .any || time != .any }

    private var fishFilters: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 5) {
                Menu {
                    Button("不限季节") { matchNow = false; season = nil }
                    ForEach(0..<4) { value in
                        Button(StardewWikiCatalog.seasons[value]) { matchNow = false; season = value }
                    }
                } label: {
                    filterLabel(season.map { StardewWikiCatalog.seasons[$0] } ?? "季节")
                }
                Menu {
                    ForEach(StardewWikiWeather.allCases, id: \.self) { value in
                        Button(value.title) { matchNow = false; weather = value }
                    }
                } label: { filterLabel(weather == .any ? "天气" : weather.title) }
                Menu {
                    ForEach(FishTime.allCases, id: \.self) { value in
                        Button(value.rawValue) { matchNow = false; time = value }
                    }
                } label: { filterLabel(time == .any ? "时段" : time.rawValue) }
                SVWorkbenchButton(model: model, title: "按当前条件", selected: matchNow, height: 34) {
                    matchNow.toggle()
                }.frame(minWidth: 90)
            }
            if matchNow {
                SVText(model: model, value: "\(model.season)季 · \(model.number("rain") == 0 ? "非雨天" : "雨天") · \(model.time)", height: 15)
            }
        }
    }

    private func filterLabel(_ title: String) -> some View {
        SVText(model: model, value: title, height: 16, fitWidth: 65)
            .frame(maxWidth: .infinity, minHeight: 34)
            .background(SVBox(model: model, edge: 5, fill: svCream))
    }

    private func matchingCatches(_ entry: StardewWikiEntry) -> [StardewWikiCatch] {
        let selectedSeason = matchNow ? model.number("season") : season
        let selectedWeather: StardewWikiWeather = matchNow ? (model.number("rain") == 0 ? .sun : .rain) : weather
        let now = model.number("time")
        return (entry.catches ?? []).filter {
            (!matchNow || $0.special != true) &&
                $0.matches(season: selectedSeason, weather: selectedWeather, hours: matchNow ? now..<(now + 1) : time.hours)
        }
    }

    private func article(_ reference: StardewWikiReference) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            if let catalog = store.catalog, let entry = catalog.entry(reference) {
                HStack(spacing: 8) {
                    entryIcon(entry, size: 34)
                    Text(verbatim: entry.name)
                        .font(.system(size: 24, weight: .semibold)).lineLimit(2).minimumScaleFactor(0.75)
                    Spacer(minLength: 0)
                    SVText(model: model, value: entry.category.title, height: 18)
                }
                articleSections(entry, catalog: catalog)
            } else {
                Text(verbatim: reference.title).font(.system(size: 24, weight: .semibold))
                message("本地百科还没有这项资料。")
                Spacer(minLength: 0)
            }
        }
    }

    private func articleSections(_ entry: StardewWikiEntry, catalog: StardewWikiCatalog) -> some View {
        let sources = entry.sources ?? []
        let uses = entry.uses ?? []
        let quests = entry.quests ?? []
        let madeBy = catalog.recipes(for: entry)
        let usedBy = catalog.recipes(using: entry)
        let available = BookSection.allCases.filter {
            switch $0 {
            case .overview: return true
            case .sources: return !sources.isEmpty
            case .uses: return !uses.isEmpty
            case .recipes: return !madeBy.isEmpty || !usedBy.isEmpty
            case .quests: return !quests.isEmpty
            }
        }
        let current = available.contains(section) ? section : .overview
        return VStack(alignment: .leading, spacing: 6) {
            if available.count > 1 {
                HStack(spacing: 4) {
                    ForEach(available, id: \.self) { choice in
                        let title = choice.title(for: entry)
                        SVWorkbenchButton(model: model, title: title, selected: current == choice, height: 34) {
                            section = choice
                        }
                        .frame(maxWidth: .infinity)
                    }
                }
            }
            ScrollView(.vertical) {
                LazyVStack(alignment: .leading, spacing: 6) {
                    switch current {
                    case .overview: overview(entry)
                    case .sources: relations(sources, catalog: catalog, showRecipeLink: !madeBy.isEmpty)
                    case .uses: relations(uses, catalog: catalog)
                    case .quests: relations(quests, catalog: catalog)
                    case .recipes:
                        ForEach(madeBy) { recipe in recipeCard(recipe, catalog: catalog) }
                        if !usedBy.isEmpty {
                            SVText(model: model, value: "可用于这些配方", height: 20)
                            ForEach(usedBy) { recipe in
                                if let product = catalog.entry(id: recipe.product) {
                                    let count = recipe.ingredients.first { $0.target == entry.id }?.amount
                                    let detail = count.map { recipe.kind.title + "需要 \($0) × " + entry.name } ??
                                        "可作为类别材料"
                                    articleRow(product.name, detail, target: product) {
                                        open(product)
                                        section = .recipes
                                    }
                                }
                            }
                        }
                    }
                }
                .padding(2).frame(maxWidth: .infinity, alignment: .leading)
            }
            .id(entry.id + current.rawValue)
            .scrollBounceBehavior(.basedOnSize)
        }
    }

    @ViewBuilder private func overview(_ entry: StardewWikiEntry) -> some View {
        if let summary = entry.summary, !summary.isEmpty {
            message(summary)
        }
        ForEach(entry.facts.indices, id: \.self) { index in
            let fact = entry.facts[index]
            factRow(fact.label, fact.value)
        }
        let catches = category == .fish && filteredFish ? matchingCatches(entry) : entry.catches ?? []
        if !catches.isEmpty {
            SVText(model: model, value: "钓点与条件", height: 22)
            ForEach(catches.indices, id: \.self) { catchRow(catches[$0]) }
        }
        if entry.category == .fish && category == .fish && filteredFish && catches.isEmpty {
            message("当前筛选条件下没有对应水域。")
        }
    }

    private func relations(_ rows: [StardewWikiRelation], catalog: StardewWikiCatalog,
                           showRecipeLink: Bool = false) -> some View {
        ForEach(rows.indices, id: \.self) { index in
            let row = rows[index]
            if let id = row.target, let target = catalog.entry(id: id), id != reference?.id {
                articleRow(row.title, row.detail, target: target) { open(target) }
            } else if showRecipeLink && ["制作", "烹饪"].contains(row.title) {
                articleRow(row.title, row.detail) { section = .recipes }
            } else if row.title == "水域捕捞" {
                articleRow(row.title, row.detail) { section = .overview }
            } else {
                factRow(row.title, row.detail)
            }
        }
    }

    private func recipeCard(_ recipe: StardewWikiRecipe, catalog: StardewWikiCatalog) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            factRow(recipe.kind.title + "配方", "每次产出 \(recipe.amount) 件")
            ForEach(recipe.ingredients.indices, id: \.self) { index in
                let ingredient = recipe.ingredients[index]
                if let id = ingredient.target, let target = catalog.entry(id: id), id != reference?.id {
                    articleRow(ingredient.label, "需要 \(ingredient.amount) 件", target: target) { open(target) }
                } else {
                    factRow(ingredient.label, "需要 \(ingredient.amount) 件")
                }
            }
            if !recipe.unlocks.isEmpty {
                factRow("配方解锁", recipe.unlocks.joined(separator: "\n"))
            }
        }
    }

    private func articleRow(_ title: String, _ detail: String?, target: StardewWikiEntry? = nil,
                            action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(spacing: 8) {
                if let target { entryIcon(target, size: 24) }
                articleText(title, detail)
                Spacer(minLength: 0)
                SVPixelIcon(model: model, glyph: .forward).frame(width: 14, height: 14)
            }
            .padding(8).frame(minHeight: 40)
            .background(SVBox(model: model, edge: 6, fill: svCream))
            .contentShape(Rectangle())
        }
        .buttonStyle(SVPressFeedback())
        .accessibilityLabel(title)
        .accessibilityValue(detail ?? "")
    }

    private func catchRow(_ rule: StardewWikiCatch) -> some View {
        let seasons = rule.seasons.isEmpty || rule.seasons.count == 4 ? "四季" :
            rule.seasons.map { StardewWikiCatalog.seasons[$0] }.joined(separator: "、")
        let hours = rule.hours.isEmpty ? "全天" : rule.hours.map {
            clock($0[0]) + "–" + clock($0[1])
        }.joined(separator: "、")
        let conditions = [seasons, rule.weather.title, hours].joined(separator: " · ")
        return factRow(rule.place, rule.note.map { conditions + "\n" + $0 } ?? conditions)
    }

    private func clock(_ value: Int) -> String {
        (value >= 2400 ? "次日" : "") + String(format: "%02d:%02d", (value / 100) % 24, value % 100)
    }

    private func factRow(_ title: String, _ detail: String?) -> some View {
        articleText(title, detail)
            .frame(maxWidth: .infinity, alignment: .leading).padding(8)
            .background(SVBox(model: model, edge: 6, fill: svCream))
    }

    private func articleText(_ title: String, _ detail: String?) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(verbatim: title).font(.system(size: 17, weight: .semibold)).foregroundStyle(svWood)
            if let detail {
                Text(verbatim: detail).font(.system(size: 17, weight: .medium))
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    @ViewBuilder private func entryIcon(_ entry: StardewWikiEntry, size: CGFloat) -> some View {
        if entry.category == .quest {
            SVPixelIcon(model: model, glyph: .quest)
                .frame(width: size, height: size).accessibilityHidden(true)
        } else if entry.category == .villager {
            let sheet = "villager/" + String(entry.id.dropFirst("npc:".count))
            SVSprite(model: model, sheet: sheet, rect: CGRect(x: 0, y: 0, width: 16, height: 24))
                .frame(width: size, height: size)
                .task(id: sheet) { model.requestImage(sheet) }.accessibilityHidden(true)
        } else if let icon = entry.icon, let sheet = model.images["objects"], sheet.width >= 16,
                  icon < (sheet.width / 16) * (sheet.height / 16) {
            let columns = sheet.width / 16
            SVSprite(model: model, sheet: "objects",
                     rect: CGRect(x: (icon % columns) * 16, y: (icon / columns) * 16, width: 16, height: 16))
                .frame(width: size, height: size).accessibilityHidden(true)
        }
    }

    private func categoryButton(_ value: StardewWikiCategory?) -> some View {
        SVWorkbenchButton(model: model, title: value?.title ?? "全部", selected: category == value, height: 34) {
            searching = false
            category = value
        }
    }

    private func button(_ title: String, width: CGFloat, action: @escaping () -> Void) -> some View {
        SVWorkbenchButton(model: model, title: title, height: 36, action: action).frame(width: width)
    }

    private func message(_ value: String) -> some View {
        Text(verbatim: value).font(.system(size: 17, weight: .medium))
            .frame(maxWidth: .infinity, alignment: .leading).padding(8)
    }
}

private struct SVQuickCraft: View {
    @ObservedObject var model: StardewDuoModel
    @State private var selected: Int?
    @State private var visibleReceipt = 0
    @State private var readyOnly = false

    private func canCraft(_ index: Int) -> Bool { model.number("craft.\(index).ready") != 0 }

    var body: some View {
        let all = Array(0..<max(0, model.number("craft.count")))
        let ready = all.filter(canCraft)
        let ordered = readyOnly ? ready : ready + all.filter { !canCraft($0) }
        let choice = selected.flatMap { ordered.contains($0) ? $0 : nil } ?? ordered.first
        let result = model.number("craft.result")
        let receipt = result == 0 ? 0 : model.number("craft.frame")
        let message = receipt != 0 && receipt == visibleReceipt && model.number("craft.selected") == choice
            ? [1: "已制作", 2: "材料不足", 3: "请先腾出一个背包格", 4: "暂未制作"][result] : nil
        return VStack(alignment: .leading, spacing: 7) {
            HStack {
                SVText(model: model, value: "制作", height: 26)
                Spacer()
                SVWorkbenchButton(model: model, title: readyOnly ? "看全部" : "只看可做", height: 34) { readyOnly.toggle() }
                    .frame(width: 102)
            }
            if let choice {
                let summary = "可制作 \(ready.count) / \(all.count)"
                ViewThatFits(in: .horizontal) {
                    HStack(spacing: 6) {
                        SVText(model: model, value: summary, height: 18)
                        Spacer(minLength: 0)
                        if let message { SVText(model: model, value: message, height: 15) }
                    }
                    SVText(model: model, value: message ?? summary, height: 16)
                }.frame(height: 18)
                ScrollView(.vertical) {
                    LazyVStack(spacing: 4) {
                        ForEach(ordered, id: \.self) { index in
                            recipeRow(index, selected: choice == index)
                        }
                    }
                }
                details(choice)
            } else {
                Spacer()
                SVText(model: model, value: model.number("craft.frame") == 0 ? "读取配方中" :
                        readyOnly ? "当前没有可做配方" : "暂无已解锁配方")
                    .frame(maxWidth: .infinity)
                Spacer()
            }
        }
        .padding(12)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(SVBox(model: model, edge: 12, dialoguePaper: true))
        .task(id: receipt) {
            visibleReceipt = receipt
            guard receipt > 0 else { return }
            do {
                try await Task.sleep(for: .seconds(3))
                visibleReceipt = 0
            } catch {}
        }
    }

    private func recipeRow(_ index: Int, selected: Bool) -> some View {
        let title = model.text("craft.\(index).name")
        return Button { self.selected = index } label: {
            HStack(spacing: 5) {
                SVText(model: model, value: title, height: 19)
                Spacer(minLength: 2)
                SVText(model: model, value: canCraft(index) ? "可制作" : "缺材料", height: 15)
                    .opacity(canCraft(index) ? 1 : 0.65)
            }.padding(.horizontal, 8).frame(minHeight: 34)
                .background(SVBox(model: model, edge: 5, dialoguePaper: selected))
                .contentShape(Rectangle())
        }.buttonStyle(.plain).accessibilityLabel(title)
            .accessibilityAddTraits(selected ? .isSelected : [])
    }

    private func details(_ index: Int) -> some View {
        let key = "craft.\(index)"
        let count = max(0, model.number(key + ".count"))
        return VStack(alignment: .leading, spacing: 5) {
            HStack {
                SVText(model: model, value: model.text(key + ".name"), height: 22)
                Spacer(minLength: 2)
                SVWorkbenchButton(model: model, title: "制作一次", height: 32) { model.craftOne(index) }
                    .frame(width: 94).disabled(!canCraft(index)).opacity(canCraft(index) ? 1 : 0.45)
            }
            ScrollView(.vertical) {
                VStack(spacing: 3) {
                    ForEach(0..<count, id: \.self) { ingredient in
                        let part = key + ".\(ingredient)"
                        let have = model.number(part + ".have"), need = model.number(part + ".need")
                        HStack {
                            SVText(model: model, value: model.text(part + ".name"), height: 17)
                            Spacer(minLength: 2)
                            SVText(model: model, value: have >= need ? "\(have) / \(need)" : "\(have) / \(need) · 缺 \(need - have)", height: 16)
                                .foregroundStyle(have >= need ? svInk : svRed)
                        }
                    }
                }
            }.frame(height: CGFloat(min(4, max(1, count))) * 24)
        }.padding(8).background(SVBox(model: model, edge: 6))
    }
}

private struct SVChestWorkbench: View {
    @ObservedObject var model: StardewDuoModel
    @State private var chestRow = 0
    @State private var bagRow = 0
    @State private var flashID = 0
    @State private var messageID = 0

    var body: some View {
        let panel = model.chest
        let event = panel.number("chest.feedback.id")
        GeometryReader { geo in
            if panel.image != nil && panel.isAtlas {
                let width = max(1, geo.size.width - 32)
                let columns = width < 260 ? 4 : 6
                let rows = CGFloat(12 / columns)
                let gaps = (rows - 1) * 3
                let actionHeight: CGFloat = geo.size.height < 365 ? 37 : 43
                // Two trays each reserve their own header; only the grids
                // scroll if the portrait window is too short for both.
                let room = max(1, (geo.size.height - 20 - 24 - 2 * (30 + 5 + 12) - 30 - actionHeight) / 2)
                let fullEdge = max(1, floor((width - CGFloat(columns - 1) * 3) / CGFloat(columns)))
                let edge = min(fullEdge, max(min(37, fullEdge), floor((room - gaps) / rows)))
                let gridHeight = min(room, rows * edge + gaps)
                let chestSlots = panel.number("chest.slots")
                let row = max(0, min(chestRow, (chestSlots - 1) / 12))
                VStack(spacing: 6) {
                    tray("储物箱", instruction: "取出", row: row, rows: (chestSlots + 11) / 12,
                         gridHeight: gridHeight, tint: svTray, select: { chestRow = $0 }) {
                        SVWorkbenchGrid(model: model, panel: panel, chest: true,
                            indices: (row * 12)..<max(row * 12, min(chestSlots, row * 12 + 12)),
                            columns: columns, edge: edge,
                            highlight: { event > 0 && flashID == event && panel.number("chest.feedback.chest.\($0)") != 0 },
                            label: { "取出第 \($0 + 1) 格 " + panel.text("chest.item.\($0).name") },
                            tap: { model.tapRegion("chest.slot.\($0)", presentation: panel, action: "menu_take") })
                    }
                    tray("随身背包", instruction: "存入", row: bagRow, rows: model.slots / 12,
                         gridHeight: gridHeight, tint: svQuiet, select: { bagRow = $0 }) {
                        SVWorkbenchGrid(model: model, panel: panel,
                            indices: (bagRow * 12)..<(bagRow * 12 + 12), columns: columns, edge: edge,
                            highlight: { event > 0 && flashID == event && panel.number("chest.feedback.bag.\($0)") != 0 },
                            label: { index in "存入第 \(index + 1) 格 \(model.itemName(index))" },
                            tap: { model.tapRegion("bag.slot.\($0)", presentation: panel, action: "menu_store") })
                    }
                    Spacer(minLength: 0)
                    feedbackLine(panel, visible: messageID == event && event > 0)
                    HStack(spacing: 5) {
                        SVWorkbenchButton(model: model, title: "同类归箱", height: actionHeight, emphasized: true) {
                            model.tapRegion("chest.fill", presentation: panel, action: "menu_fill")
                        }.disabled(panel.rect("chest.fill").isEmpty)
                        SVWorkbenchButton(model: model, title: "整理箱子", height: actionHeight) {
                            model.menuTouch("menu_organize_chest", .zero, presentation: panel)
                        }
                        SVWorkbenchButton(model: model, title: "关闭", height: actionHeight) { model.press("b") }
                    }
                }
                .padding(10)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .background(SVBox(model: model, edge: 12, dialoguePaper: true))
                .allowsHitTesting(model.panelInputReady)
            } else {
                SVText(model: model, value: "正在打开箱子", height: 23)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .task(id: event) {
            flashID = event
            messageID = event
            guard event > 0 else { return }
            do {
                try await Task.sleep(for: .milliseconds(720))
                flashID = 0
                try await Task.sleep(for: .seconds(3))
                messageID = 0
            } catch {}
        }
    }

    private func feedbackLine(_ panel: StardewPanelPresentation, visible: Bool) -> some View {
        let title = visible ? feedbackText(panel) : "点上方取出，点下方存入"
        return ViewThatFits(in: .horizontal) {
            SVText(model: model, value: title, height: 17)
            SVText(model: model, value: title, height: 13)
            Text(title).font(.system(size: 11, weight: .medium)).lineLimit(2)
        }
        .padding(.horizontal, 7)
        .frame(maxWidth: .infinity, minHeight: 30, maxHeight: 30)
        .background(SVBox(model: model, edge: 5, dialoguePaper: !visible))
    }

    private func feedbackText(_ panel: StardewPanelPresentation) -> String {
        let action = panel.number("chest.feedback.action")
        if action == 4 { return panel.number("chest.feedback.result") == 0 ? "储物箱已整理" : "储物箱已经整齐" }
        switch panel.number("chest.feedback.result") {
        case 2: return action == 2 ? "背包已满" : "储物箱已满"
        case 1: return action == 3 ? "没有可合并的同类物品" : "这次没有移动物品"
        default: break
        }
        let count = panel.number("chest.feedback.count")
        let pieces = (0..<min(3, max(0, count))).map { n in
            "\(panel.text("chest.feedback.\(n).name")) +\(panel.number("chest.feedback.\(n).count"))"
        }
        let verb = action == 2 ? "取出" : action == 3 ? "已归箱" : "存入"
        let destination = action == 2 ? "bag" : "chest"
        let visibleRow = action == 2 ? bagRow : chestRow
        let rows = (0..<(action == 2 ? 36 : panel.number("chest.slots"))).filter {
            $0 / 12 != visibleRow && panel.number("chest.feedback.\(destination).\($0)") != 0
        }.map { $0 / 12 + 1 }
        let other = Set(rows).sorted().map(String.init).joined(separator: "、")
        return verb + " " + pieces.joined(separator: " · ") + (count > 3 ? " 等 \(count) 种" : "") +
            (other.isEmpty ? "" : " · 第 \(other) 排")
    }

    private func tray<Content: View>(_ title: String, instruction: String, row: Int, rows: Int,
                                     gridHeight: CGFloat, tint: Color, select: @escaping (Int) -> Void,
                                     @ViewBuilder content: () -> Content) -> some View {
        VStack(spacing: 5) {
            HStack(spacing: 5) {
                ViewThatFits(in: .horizontal) {
                    HStack(spacing: 5) {
                        SVText(model: model, value: title, height: 22)
                        SVText(model: model, value: instruction, height: 15)
                            .padding(.horizontal, 5).padding(.vertical, 2).background(svCream.opacity(0.8))
                    }.fixedSize(horizontal: true, vertical: false)
                    SVText(model: model, value: title, height: 18)
                }
                Spacer(minLength: 2)
                SVWorkbenchRows(model: model, row: row, count: rows, compact: true, select: select)
                    .frame(maxWidth: 158)
            }.frame(height: 30)
            ScrollView(.vertical) {
                content().frame(maxWidth: .infinity)
            }.scrollBounceBehavior(.basedOnSize).frame(height: gridHeight).id(row)
        }.padding(6).background(SVBox(model: model, edge: 7, fill: tint))
    }
}

// Fit the complete native menu and map its touches back to the same crop.
private struct SVLiveMenu: UIViewRepresentable {
    @ObservedObject var model: StardewDuoModel
    let panel: StardewPanelPresentation
    let image: CGImage
    func makeUIView(context: Context) -> SVFittedMenu { SVFittedMenu() }
    func updateUIView(_ view: SVFittedMenu, context: Context) {
        let width = max(1, panel.number("ui.viewportW")), height = max(1, panel.number("ui.viewportH"))
        let dialogue = panel.page == StardewDuoModel.dialoguePage
        let viewport = CGSize(width: width, height: height)
        view.update(image: image, crop: panel.menuCrop(in: viewport), viewport: viewport,
                    topAligned: dialogue)
        view.picture.scrollsVertically = panel.page == 4
        view.picture.event = { kind, point in
            if panel.page == StardewDuoModel.fishingPage {
                model.fishingTouch(kind, presentation: panel)
                return
            }
            if kind == "scroll_up" || kind == "scroll_down" {
                model.menuTouch("menu_" + kind, point, presentation: panel)
                return
            }
            if panel.page == 8, model.stackSplit != .none, kind == "move" { return }
            let name = kind == "down" ? "menu_down" : kind == "move" ? "menu_drag" : "menu_up"
            model.menuTouch(name, point, presentation: panel)
        }
    }
}
private final class SVFittedMenu: UIView {
    let picture = SVTouchPicture()
    private var crop = CGRect.zero
    private var topAligned = false
    override init(frame: CGRect) {
        super.init(frame: frame)
        backgroundColor = .clear
        picture.layer.magnificationFilter = .nearest
        picture.layer.minificationFilter = .nearest
        addSubview(picture)
    }
    required init?(coder: NSCoder) { fatalError() }
    func update(image: CGImage, crop: CGRect, viewport: CGSize, topAligned: Bool = false) {
        guard !crop.isNull, crop.width > 0, crop.height > 0 else { return }
        let source = CGRect(x: crop.minX * CGFloat(image.width) / viewport.width,
                            y: crop.minY * CGFloat(image.height) / viewport.height,
                            width: crop.width * CGFloat(image.width) / viewport.width,
                            height: crop.height * CGFloat(image.height) / viewport.height).integral
        guard let clipped = image.cropping(to: source) else { return }
        picture.layer.contents = clipped
        picture.logicalCrop = crop
        if crop != self.crop || topAligned != self.topAligned {
            self.crop = crop
            self.topAligned = topAligned
            setNeedsLayout()
        }
    }
    override func layoutSubviews() {
        super.layoutSubviews()
        guard crop.width > 0, crop.height > 0 else { return }
        let scale = min(bounds.width / crop.width, bounds.height / crop.height)
        let width = crop.width * scale, height = crop.height * scale
        picture.frame = CGRect(x: bounds.midX - width / 2,
                               y: topAligned ? bounds.minY : bounds.midY - height / 2,
                               width: width, height: height)
    }
}
private final class SVTouchPicture: UIView {
    var logicalCrop = CGRect.zero
    var event: ((String, CGPoint) -> Void)?
    let candidate = CAShapeLayer()
    var scrollsVertically = false
    private var activeEvent: ((String, CGPoint) -> Void)?
    private var point = CGPoint.zero
    private var scrollOrigin: CGFloat = 0
    private var lastMove: CFTimeInterval = 0
    override init(frame: CGRect) { super.init(frame: frame); isOpaque = false; layer.isOpaque = false; layer.addSublayer(candidate) }
    required init?(coder: NSCoder) { fatalError() }
    private func location(_ touch: UITouch) -> CGPoint {
        let p = touch.location(in: self)
        return CGPoint(x: logicalCrop.minX + p.x / max(1, bounds.width) * logicalCrop.width,
                       y: logicalCrop.minY + p.y / max(1, bounds.height) * logicalCrop.height)
    }
    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent?) {
        guard let touch = touches.first else { return }
        point = location(touch)
        scrollOrigin = point.y
        activeEvent = self.event
        lastMove = 0
        activeEvent?("down", point)
    }
    override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent?) {
        guard let touch = touches.first else { return }
        point = location(touch)
        if scrollsVertically {
            let delta = point.y - scrollOrigin
            if abs(delta) >= 44 {
                activeEvent?(delta < 0 ? "scroll_down" : "scroll_up", point)
                scrollOrigin = point.y
            }
            return
        }
        let now = CACurrentMediaTime()
        if now - lastMove > 0.05 {
            activeEvent?("move", point)
            lastMove = now
        }
    }
    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        if let touch = touches.first { point = location(touch) }
        finish()
    }
    private func finish(_ kind: String = "up") {
        activeEvent?(kind, point)
        activeEvent = nil
    }
    override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent?) { finish("cancel") }
    override func didMoveToWindow() {
        super.didMoveToWindow()
        if window == nil { finish("cancel") }
    }
}

private struct SVFurniturePage: View {
    @ObservedObject var model: StardewDuoModel
    private func text(_ value: String, _ height: CGFloat = 20) -> some View { SVText(model: model, value: value, height: height) }
    private func button(_ value: String, _ action: @escaping () -> Void) -> some View {
        Button(action: action) {
            text(value, 20).padding(.horizontal, 7).frame(minHeight: 44)
                .background(SVBox(model: model, edge: 5)).contentShape(Rectangle())
        }.buttonStyle(.plain)
    }
    var body: some View {
        VStack(spacing: 5) {
            HStack {
                text("家具布置", 24); Spacer()
                button("旋转 A") { model.action("furniture_rotate") }
                button("收回 Y") { model.action("furniture_remove") }
            }
            if let image = model.furnitureFrame {
                SVRoomCanvas(model: model, image: image)
                    .accessibilityLabel("实时房间视图，选中家具后拖放")
            }
            ScrollView {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 68), spacing: 5)], spacing: 5) {
                    ForEach(0..<max(0, min(512, model.number("room.count"))), id: \.self) { i in
                        Button { model.action("furniture_select", i) } label: {
                            SVSprite(model: model, sheet: "furniture", rect: CGRect(x: model.number("furniture.\(i).sx"), y: model.number("furniture.\(i).sy"), width: max(1, model.number("furniture.\(i).sw")), height: max(1, model.number("furniture.\(i).sh"))))
                                .frame(width: 38, height: 38).padding(4).background(SVBox(model: model, edge: 4))
                        }.buttonStyle(.plain).accessibilityLabel("选择房间家具 \(i + 1)")
                    }
                    ForEach(0..<model.slots, id: \.self) { i in
                        if model.number("item.\(i).kind") == 3, model.number("item.\(i).present") != 0 {
                            button("背包 \(i + 1)") { model.action("furniture_inventory", i) }
                        }
                    }
                }
            }.frame(height: 98)
            text(model.number("room.selected") != 0 ? "拖到目标格：绿色可放 / 红色受阻" : model.number("room.count") == 0 ? "进入房间后选择家具，也可从背包放置" : "先选择一件家具，再拖到房间中的目标格", 17)
        }.padding(10)
    }
}
private struct SVRoomCanvas: UIViewRepresentable {
    @ObservedObject var model: StardewDuoModel
    let image: CGImage
    func makeUIView(context: Context) -> SVFittedMenu { SVFittedMenu() }
    func updateUIView(_ view: SVFittedMenu, context: Context) {
        let frame = CGSize(width: image.width, height: image.height)
        let x = CGFloat(model.number("room.x")), y = CGFloat(model.number("room.y"))
        let w = CGFloat(max(1, model.number("room.w"))), h = CGFloat(max(1, model.number("room.h")))
        let mapW = CGFloat(max(64, model.number("room.mapW"))), mapH = CGFloat(max(64, model.number("room.mapH")))
        let crop = CGRect(x: -x / w * frame.width, y: -y / h * frame.height,
                          width: mapW / w * frame.width, height: mapH / h * frame.height)
            .intersection(CGRect(origin: .zero, size: frame))
        view.update(image: image, crop: crop, viewport: frame)
        view.picture.event = { kind, point in
            guard kind != "cancel", model.number("room.selected") != 0 else { return }
            let tx = max(0, min(512, Int((x + point.x / frame.width * w) / 64)))
            let ty = max(0, min(512, Int((y + point.y / frame.height * h) / 64)))
            model.action(kind == "up" ? "furniture_place" : "furniture_preview", (ty << 16) | tx)
        }
        let p = view.picture, scaleX = p.bounds.width / max(1, crop.width) * frame.width / w, scaleY = p.bounds.height / max(1, crop.height) * frame.height / h
        let originX = x + crop.minX / frame.width * w, originY = y + crop.minY / frame.height * h
        let rect = CGRect(x: (CGFloat(model.number("room.tileX")) * 64 - originX) * scaleX,
                          y: (CGFloat(model.number("room.tileY")) * 64 - originY) * scaleY,
                          width: CGFloat(max(64, model.number("room.itemW"))) * scaleX,
                          height: CGFloat(max(64, model.number("room.itemH"))) * scaleY)
        p.candidate.path = CGPath(rect: rect, transform: nil); p.candidate.isHidden = model.number("room.selected") == 0
        let color = model.number("room.valid") != 0 ? UIColor.green : UIColor.red
        p.candidate.fillColor = color.withAlphaComponent(0.25).cgColor; p.candidate.strokeColor = color.cgColor; p.candidate.lineWidth = 2
    }
}

@MainActor private weak var activeStardewModel: StardewDuoModel?
@MainActor func stardewCompanionUIState(_ hidden: Int32, _ physical: Int32, _ visible: Int32) {
    activeStardewModel?.presentation(hidden: hidden != 0, physical: physical != 0, visible: visible != 0)
}
@objc(StardewCompanionBridge) @MainActor final class StardewCompanionBridge: NSObject, NativeCompanionProvider {
    static var enabled: Bool { isStardewCompanion() }
    static func makeController() -> UIViewController {
        dm_gamepad_pixel_theme(1)
        let model = StardewDuoModel(); activeStardewModel = model
        let controller = GameHostingController(rootView: StardewDuoView(model: model))
        controller.view.clipsToBounds = true
        return controller
    }
    static func presentation(_ hidden: Int32, _ physical: Int32, _ visible: Int32) {
        stardewCompanionUIState(hidden, physical, visible)
    }
}
