import SwiftUI
import UIKit

func companionText(_ key: String) -> String {
    var bundle = Bundle.main
    let language = ProcessInfo.processInfo.environment["DM_LANG"] ?? (bundle.object(forInfoDictionaryKey: "DMLanguage") as? String ?? "")
    if language.hasPrefix("zh"), let path = bundle.path(forResource: "zh-Hans", ofType: "lproj"), let translated = Bundle(path: path) { bundle = translated }
    return bundle.localizedString(forKey: key, value: key, table: "Companion")
}

@objc @MainActor protocol NativeCompanionProvider {
    static var enabled: Bool { get }
    static func makeController() -> UIViewController
    static func presentation(_ hidden: Int32, _ physical: Int32, _ visible: Int32)
}

@MainActor @_cdecl("starduo_companion_controller")
public func starDuoCompanionController() -> UnsafeMutableRawPointer {
    Unmanaged.passRetained(StardewCompanionBridge.makeController()).toOpaque()
}
@MainActor @_cdecl("starduo_companion_presentation")
public func starDuoCompanionPresentation(_ visible: Int32) {
    StardewCompanionBridge.presentation(0, starduo_physical_pad(), visible)
}
@MainActor @_cdecl("starduo_controls_editor")
public func starDuoControlsEditor(_ owner: UnsafeMutableRawPointer, _ portrait: Int32) {
    let controller = Unmanaged<UIViewController>.fromOpaque(owner).takeUnretainedValue()
    let editor = GameHostingController(rootView: TouchControlsEditor(portrait: portrait != 0))
    editor.orientationOwner = controller
    controller.present(editor, animated: true)
}
