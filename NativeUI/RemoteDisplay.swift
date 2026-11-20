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
}

@MainActor @_cdecl("starduo_orientation_mask")
public func pcOrientationMask() -> UInt {
    return (PcRemoteDisplay.landscapePhone ? UIInterfaceOrientationMask.landscape : .all).rawValue
}

@MainActor @_cdecl("starduo_apply_orientation")
public func pcApplyOrientation(_ pointer: UnsafeMutableRawPointer?) {
    guard PcRemoteDisplay.landscapePhone, let pointer else { return }
    let window = Unmanaged<UIWindow>.fromOpaque(pointer).takeUnretainedValue()
    guard let scene = window.windowScene, !scene.interfaceOrientation.isLandscape else { return }
    window.rootViewController?.setNeedsUpdateOfSupportedInterfaceOrientations()
    scene.requestGeometryUpdate(.iOS(interfaceOrientations: .landscape)) { error in
        NSLog("Stardew orientation: %@", error.localizedDescription)
    }
}
