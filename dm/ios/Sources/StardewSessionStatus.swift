// Read-only presentation of native transport and atomic save results.
import Foundation

struct StardewSessionStatus: Equatable {
    private(set) var connection = "单人游戏"
    private(set) var saving = "睡觉后保存"
    private(set) var ended = false
    private(set) var networkError = false
    private(set) var saveError = 0
    private var previousRole = 0
    private var wasOnline = false
    private var previousCommits: Int?
    private var savedUntil: TimeInterval = 0
    private var wasReady = false
    // Keep the last admitted role while the original game returns to its title.
    // A host must recreate its room; a client must join that host again.
    var isHost: Bool { previousRole == 2 }

    mutating func update(_ values: [String: Any], now: TimeInterval) {
        func n(_ key: String) -> Int { (values[key] as? NSNumber)?.intValue ?? 0 }
        let ready = n("stardew.ready") != 0
        let role = n("stardew.multiplayer_mode")
        let state = n("host.lan.state")
        let transportOnline = state == 3 || state == 5
        let online = ready && role != 0 && transportOnline
        let commits = n("host.save.commits")
        if ready && !wasReady { previousCommits = commits; savedUntil = 0 }
        if ready, let before = previousCommits, commits > before { savedUntil = now + 12 }
        previousCommits = commits; wasReady = ready
        if online { wasOnline = true; previousRole = role; ended = false }
        else if wasOnline && !transportOnline { ended = true }
        // Loading a single-player farm ends the previous co-op notice.
        if ready && role == 0 { ended = false; wasOnline = false; previousRole = 0 }
        networkError = state == 6
        if networkError { connection = "局域网不可用" }
        else if ended { connection = previousRole == 2 ? "房间已关闭" : "连接已结束" }
        else if transportOnline {
            let count = n("host.lan.count"), capacity = n("host.lan.capacity")
            let title = state == 3 ? "房主" : "客机"
            connection = ready ? "\(title) \(count)/\(capacity)" : "已连接 · 正在进入"
        } else if state == 4 { connection = "等待加入房间" }
        else if state == 2 { connection = "等待创建房间" }
        else { connection = ready ? "单人游戏" : "局域网合作" }
        saveError = n("host.save.error")
        if saveError != 0 { saving = "本机保存失败" }
        else if online && role == 1 { saving = "由房主保存" }
        else if ended && previousRole == 1 { saving = "进度以房主存档为准" }
        else if ended && previousRole == 2 { saving = "进度以上次保存为准" }
        else if n("host.save.busy") != 0 { saving = "正在提交存档" }
        else if ready && now < savedUntil { saving = "保存完成" }
        else { saving = ready ? "睡觉后保存" : "载入后查看保存状态" }
    }
}
