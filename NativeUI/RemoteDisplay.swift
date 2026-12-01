import UIKit
import Darwin

@MainActor enum PcRemoteDisplay {
    static let landscapePhone: Bool = {
        guard UIDevice.current.userInterfaceIdiom == .phone else { return false }
        var info = utsname()
        uname(&info)
        let hardware = withUnsafeBytes(of: &info.machine) { String(decoding: $0.prefix { $0 != 0 }, as: UTF8.self) }
        #if targetEnvironment(simulator)
        let model = ProcessInfo.processInfo.environment["SIMULATOR_MODEL_IDENTIFIER"] ?? hardware
        #else
        let model = hardware
        #endif
        return model != "iPhone19,4" // iPhone Duo has a two-panel portrait layout.
    }()
    static var playing = false
    static var companion = false
    private static var settingsOrientation: UIInterfaceOrientation = .unknown

    static var gameMask: UIInterfaceOrientationMask { landscapePhone ? .landscape : .all }
    static var mask: UIInterfaceOrientationMask {
        (playing || companion) ? gameMask : (landscapePhone ? .allButUpsideDown : .all)
    }

    static func setCompanion(_ active: Bool) {
        guard companion != active else { return }
        let window = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
            .first { $0.activationState == .foregroundActive || $0.activationState == .foregroundInactive }?.keyWindow
        if active { settingsOrientation = window?.windowScene?.interfaceOrientation ?? .unknown }
        companion = active
        apply(to: window, returning: !active && !playing)
    }

    static func apply(to window: UIWindow?, returning: Bool = false) {
        guard landscapePhone, let window, let scene = window.windowScene else { return }
        var controller = window.rootViewController
        while let visible = controller {
            visible.setNeedsUpdateOfSupportedInterfaceOrientations()
            controller = visible.presentedViewController
        }
        var requested = mask
        if requested == .landscape {
            if scene.interfaceOrientation.isLandscape { return }
        } else if returning {
            let device = UIDevice.current.orientation
            if device == .portrait || (!device.isValidInterfaceOrientation && settingsOrientation == .portrait) {
                requested = .portrait
            }
        } else { return }
        scene.requestGeometryUpdate(.iOS(interfaceOrientations: requested)) { error in
            NSLog("Stardew orientation: %@", error.localizedDescription)
        }
    }
}

@MainActor @_cdecl("starduo_orientation_mask")
public func pcOrientationMask() -> UInt {
    PcRemoteDisplay.mask.rawValue
}

@MainActor @_cdecl("starduo_game_orientation_mask")
public func pcGameOrientationMask() -> UInt { PcRemoteDisplay.gameMask.rawValue }

@MainActor @_cdecl("starduo_set_playing_orientation")
public func pcSetPlayingOrientation(_ active: Int32, _ pointer: UnsafeMutableRawPointer?) {
    let wasPlaying = PcRemoteDisplay.playing
    PcRemoteDisplay.playing = active != 0
    PcRemoteDisplay.companion = false
    PcRemoteDisplay.apply(to: pointer.map { Unmanaged<UIWindow>.fromOpaque($0).takeUnretainedValue() },
                          returning: wasPlaying && active == 0)
}

@MainActor @_cdecl("starduo_apply_orientation")
public func pcApplyOrientation(_ pointer: UnsafeMutableRawPointer?) {
    PcRemoteDisplay.apply(to: pointer.map { Unmanaged<UIWindow>.fromOpaque($0).takeUnretainedValue() })
}
