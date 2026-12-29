import Foundation

// A single private staging root per allowed build. Its presence never confers a licence.
// No credentials or device data are used for the key. Every run reacquires entitlement
// and re-hashes actual bytes, including writes not yet flushed to the journal.
enum LabTransfer {
    static func prepare(_ root:URL) throws {
        let fm=FileManager.default
        guard root.lastPathComponent == "partial-\(EntitlementGate.app)-\(EntitlementGate.build)",
              root.deletingLastPathComponent().lastPathComponent=="SteamLab" else {
            throw CocoaError(.fileWriteInvalidFileName)
        }
        try fm.createDirectory(at:root,withIntermediateDirectories:true)
        for url in [root,root.appendingPathComponent("common"),root.appendingPathComponent("downloading")] {
            if (try? url.resourceValues(forKeys:[.isSymbolicLinkKey]).isSymbolicLink)==true {throw CocoaError(.fileWriteNoPermission)}
        }
        // Keep all pending hints intact until an eligible server and manifest are available.
    }
}
struct TransferMeter {
    var done: UInt64=0, total: UInt64=0, reused: UInt64=0
    var checking=false,round=0
    var backgroundBytes: UInt64=0
    var lastBackground: UInt64?
    var backgroundChunks = 0, backgroundSeconds = 0
    var backgroundSince: Double?
    mutating func markBackground(_ active:Bool,now:Double) {
        if active {
            if backgroundSince==nil {backgroundSince=now}
            if lastBackground==nil {lastBackground=done}
        } else {
            if let start=backgroundSince {backgroundSeconds+=Int(max(0,now-start))}
            backgroundSince=nil;lastBackground=nil
        }
    }
    mutating func observe(_ progress: SteamDownloadProgress, background:Bool) {
        checking=progress.phase == .checking
        done=progress.doneBytes;total=progress.totalBytes;reused=progress.reusedBytes
        if !checking && progress.phase == .downloading && background,
           let base=lastBackground, done>base {
            backgroundBytes+=done-base
            backgroundChunks+=1
        }
        lastBackground=background && !checking ? done : nil
    }
    func value(_ key:Int32) -> Int64 {
        switch key {
        case 0:return Int64(clamping:done)
        case 1:return Int64(clamping:total)
        case 2:return Int64(clamping:reused)
        case 3:return checking ? 1 : 0
        case 4:return Int64(round)
        case 5:return Int64(clamping:backgroundBytes)
        case 6:return Int64(backgroundChunks)
        case 7:return Int64(backgroundSeconds+Int(max(0,backgroundSince.map{LabRoutes.now()-$0} ?? 0)))
        default:break
        }
        let (s,rate)=LabRoutes.shared.snapshot(track:key==8)
        switch key {
        case 8:return Int64(rate)
        case 10:return Int64(s.candidates)
        case 11:return Int64(s.completed)
        case 12:return Int64(s.failed)
        case 13:return Int64(s.timeouts)
        case 17:return Int64(s.offered)
        case 18:return Int64(s.noTLS)
        case 19:return Int64(s.other)
        case 20:return Int64(s.unclassified)
        case 21:return Int64(s.probes)
        case 22:return Int64(s.tlsFailures)
        case 23:return Int64(s.firstMs)
        case 24:return Int64(s.used)
        case 25:return Int64(s.recoveries)
        case 26:return Int64(s.changes)
        case 27:return Int64(s.lastError)
        case 28:return Int64(s.redirects)
        case 29:return Int64(s.longestMs)
        case 30:return Int64(s.elapsedMs)
        case 31:return Int64(clamping:s.bytes)
        default:return 0
        }
    }
}
