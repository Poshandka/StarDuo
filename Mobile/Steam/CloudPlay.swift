import UIKit

// Retained only after the player explicitly chooses overnight upload for a matched farm.
@MainActor final class CloudPlay {
    static private(set) var current: CloudPlay?
    let slot: FarmSlot
    private let player: Int64
    private let sync: FarmSync
    private let service: CloudService
    private var pending: Int?
    private var job: Task<Void, Never>?
    private var paused = false

    private init(_ service: CloudService, _ sync: FarmSync, _ farm: CloudFarm) {
        self.service = service
        self.sync = sync
        slot = farm.slot
        player = farm.progress.player
    }

    static func start(_ service: CloudService, _ sync: FarmSync, _ farm: CloudFarm) {
        current = CloudPlay(service, sync, farm)
    }

    static func stop() {
        guard let active = current else { return }
        current = nil
        active.job?.cancel()
        Task { await active.service.close() }
    }

    private func notice(_ text: String) {
        guard UIApplication.shared.applicationState == .active,
              let window = UIApplication.shared.connectedScenes.compactMap({ $0 as? UIWindowScene })
                  .first(where: { $0.activationState == .foregroundActive })?.keyWindow else { return }
        let label = UILabel()
        label.text = text
        label.textAlignment = .center
        label.numberOfLines = 0
        label.backgroundColor = UIColor(white: 0.1, alpha: 0.88)
        label.textColor = .white
        label.font = .preferredFont(forTextStyle: .footnote)
        label.layer.cornerRadius = 10
        label.clipsToBounds = true
        let width = max(100, min(window.bounds.width - 48, 420))
        let height = label.sizeThatFits(CGSize(width: width - 16, height: .greatestFiniteMagnitude)).height + 20
        label.frame = CGRect(x: (window.bounds.width - width)/2, y: window.safeAreaInsets.top + 12,
                             width: width, height: height)
        window.addSubview(label)
        UIAccessibility.post(notification: .announcement, argument: text)
        UIView.animate(withDuration: 0.3, delay: 4, options: [], animations: { label.alpha = 0 },
                       completion: { _ in label.removeFromSuperview() })
    }

    func saved(_ name: String, date: Int) {
        guard name == slot.name && !paused else { return }
        pending = date
        guard job == nil else { return }
        job = Task { [self] in
            defer { job = nil }
            var delay: UInt64 = 5
            while let day = pending, !Task.isCancelled {
                if UIApplication.shared.applicationState != .active {
                    try? await Task.sleep(nanoseconds: 2_000_000_000)
                    continue
                }
                do {
                    _ = try await sync.overnight(slot, player: player, date: day)
                    if day == pending {
                        pending = nil
                        notice("过夜存档已同步到 Steam")
                    }
                } catch {
                    guard !Task.isCancelled else { return }
                    if LabNetwork.retryable(LabNetwork.diagnostic(error)) {
                        if delay == 5 { notice("进度已存到本机，恢复连接后将重试") }
                        try? await Task.sleep(nanoseconds: delay * 1_000_000_000)
                        delay = min(60, delay * 2)
                        continue
                    }
                    paused = true
                    notice((error as? CloudFailure)?.rawValue ?? "Steam 上传暂停，请重开应用比较存档。")
                    return
                }
            }
        }
    }
}

@_cdecl("sd_cloud_active")
@MainActor public func activeCloudFarm() -> UInt64 { CloudPlay.current?.slot.id ?? 0 }

@_cdecl("sd_cloud_end")
@MainActor public func endCloudPlay() { CloudPlay.stop() }

@_cdecl("sd_cloud_saved")
@MainActor public func cloudSaved(_ name: UnsafePointer<CChar>, _ date: Int32) {
    CloudPlay.current?.saved(String(cString: name), date: Int(date))
}
