import Foundation

@main struct SessionChecks {
    static func main() {
        var session = StardewSessionStatus()
        var values: [String: Any] = ["stardew.ready": 1, "stardew.multiplayer_mode": 1,
            "host.lan.state": 5, "host.lan.count": 2, "host.lan.capacity": 4, "host.save.commits": 8]
        session.update(values, now: 0)
        precondition(session.connection == "客机 2/4" && session.saving == "由房主保存")
        values["host.save.commits"] = 9
        session.update(values, now: 1)
        precondition(session.saving == "由房主保存") // Local preferences are not the host's farm save.
        values["stardew.ready"] = 0; values["stardew.multiplayer_mode"] = 0
        values["host.lan.state"] = 0; values["host.lan.count"] = 0
        session.update(values, now: 2)
        precondition(session.ended && session.connection == "连接已结束")
        values["host.lan.state"] = 4
        session.update(values, now: 3)
        precondition(session.ended) // Opening Join does not mean a game session has resumed.
        values["host.lan.state"] = 5; values["stardew.ready"] = 1; values["stardew.multiplayer_mode"] = 1
        values["host.lan.count"] = 2
        session.update(values, now: 4)
        precondition(!session.ended && session.connection == "客机 2/4")
        values["host.save.error"] = 28
        session.update(values, now: 5)
        precondition(session.saving == "本机保存失败")
        values["host.save.error"] = 0; values["stardew.multiplayer_mode"] = 2; values["host.lan.state"] = 3
        session.update(values, now: 6)
        precondition(session.connection == "房主 2/4" && session.isHost)
        values["host.save.busy"] = 1
        session.update(values, now: 7); precondition(session.saving == "正在提交存档")
        values["host.save.busy"] = 0; values["host.save.commits"] = 10
        session.update(values, now: 8); precondition(session.saving == "保存完成")
        session.update(values, now: 21); precondition(session.saving == "睡觉后保存")
        values["host.lan.state"] = 6
        session.update(values, now: 22); precondition(session.networkError && session.connection == "局域网不可用")
        values["stardew.ready"] = 0; values["stardew.multiplayer_mode"] = 0; values["host.lan.state"] = 2
        session.update(values, now: 22.1)
        precondition(session.ended && session.isHost && session.connection == "房间已关闭")
        precondition(session.saving == "进度以上次保存为准")
        values["host.lan.state"] = 4
        session.update(values, now: 22.2); precondition(session.ended && session.isHost) // A scan cannot change the previous role.
        values["stardew.ready"] = 1; values["stardew.multiplayer_mode"] = 1; values["host.lan.state"] = 5
        session.update(values, now: 22.3); precondition(!session.ended && !session.isHost && session.saving == "由房主保存")
        values["stardew.multiplayer_mode"] = 0; values["host.lan.state"] = 0
        session.update(values, now: 23); precondition(!session.ended && !session.isHost && session.connection == "单人游戏")
        var fresh = StardewSessionStatus()
        fresh.update(values, now: 0); precondition(fresh.saving == "睡觉后保存") // Boot commits are not a newly saved farm.
        print("Stardew session: host/client, reconnect, background loss, save ownership, failure and expiry PASS")
    }
}
