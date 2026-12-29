import Foundation

// No game, Steam account or private data required.
struct SteamDownloadProgress {
    enum Phase {case downloading,checking,finishing}
    var phase:Phase
    var totalBytes:UInt64=4096,doneBytes:UInt64=0,reusedBytes:UInt64=0
}
@main struct TransferCases {
    static func main() throws {
        let base=FileManager.default.temporaryDirectory.appendingPathComponent("fixture-"+UUID().uuidString)
        defer {try? FileManager.default.removeItem(at:base)}
        let root=base.appendingPathComponent("SteamLab/partial-413150-16826371")
        try LabTransfer.prepare(root)
        let data=root.appendingPathComponent("common/Stardew Valley/fixture")
        let journal=root.appendingPathComponent("downloading/413150/resume.journal")
        let previous=root.deletingLastPathComponent().appendingPathComponent("versions/current")
        for x in [data,journal,previous] {
            try FileManager.default.createDirectory(at:x.deletingLastPathComponent(),withIntermediateDirectories:true)
            try Data("placeholder".utf8).write(to:x)
        }
        try LabTransfer.prepare(root)
        for x in [data,journal,previous] {
            let saved=try Data(contentsOf:x)
            precondition(saved==Data("placeholder".utf8))
        }
        do {try LabTransfer.prepare(base);fatalError("invalid root accepted")}catch{}
        var m=TransferMeter()
        m.observe(.init(phase:.downloading,doneBytes:100),background:false)
        m.markBackground(true,now:10)
        m.observe(.init(phase:.downloading,doneBytes:120),background:true)
        m.observe(.init(phase:.checking,doneBytes:180,reusedBytes:180),background:true)
        m.observe(.init(phase:.downloading,doneBytes:180,reusedBytes:180),background:true)
        m.observe(.init(phase:.downloading,doneBytes:210,reusedBytes:180),background:true)
        m.markBackground(false,now:50)
        m.observe(.init(phase:.downloading,doneBytes:270,reusedBytes:180),background:false)
        precondition(m.value(5)==50 && m.value(6)==2 && m.value(7)==40 && m.value(2)==180)
        print("PASS: preserved old version and partial files, preserved journal until authorized, confined area, background excludes checks")
    }
}
