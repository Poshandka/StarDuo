
// Consumed once by the ordinary launcher to use its language, Mod and save settings.
@MainActor private var pendingLocalPlay: StarDuoLaunchDestination?
@MainActor @_cdecl("starduo_lab_play_once")
public func starDuoLabPlayOnce(_ latest: Int32) {
    pendingLocalPlay = latest != 0 ? .latest : .title
}

@MainActor private extension LauncherView {
    func tryPendingStart() {
        guard let destination = pendingLocalPlay else { return }
        let activity = UIApplication.shared.applicationState
        if activity != .active {
            // A local-only automation check may initialize without reading user input.
            let e = ProcessInfo.processInfo.environment
            guard activity == .inactive, !cloud.configured, !cloud.needsAccess,
                  e["STARDUO_REMOTE_TEST_ROLE"] == "offline", e["LAB_OPEN"] == "play" else { return }
        }
        pendingLocalPlay = nil
        requestPlay(destination)
    }
}

// Local play uses the same settings and offline save session as the launcher.
// Queue the managed callback: ShowLauncher finishes registering its state only
// after dmShowLauncher returns. Never accept a cloud conflict on the user's behalf.
@MainActor private func startLocalGame(_ parent: UIViewController, model: LauncherModel,
                                       done: @escaping @convention(c) () -> Void) -> Bool {
    guard let destination = pendingLocalPlay, let window = parent.viewIfLoaded?.window,
          window.rootViewController === parent else { return false }
    let cloud = CloudSaveModel()
    guard sd_cloud_active() != 0 || (!cloud.configured && !cloud.needsAccess) else { return false }
    pendingLocalPlay = nil
    starduo_launcher_play_pressed(destination, nil)
    DispatchQueue.main.async { [weak parent, weak window] in
        guard let parent, let window, window.rootViewController === parent else {
            starduo_launcher_play_cancelled()
            return
        }
        guard window.windowScene?.activationState != .background else {
            starduo_launcher_play_cancelled()
            return
        }
        cloud.playLocal {
            model.apply()
            dm_launch_transition()
            let action = destination == .latest ? "checkpoint" : "title"
            fputs("launcher: local \(action) requested without settings\n", stderr)
            done()
        }
    }
    return true
}
