// Supply a private directory containing the public release metadata and its
// unmodified Mac ZIP. No real application is opened or replaced by this test.
import Foundation

@main struct CheckBuilderUpdates {
    static func main() async throws {
        let args = CommandLine.arguments
        let published = try Data(contentsOf: URL(fileURLWithPath: args[1]))
        let archive = URL(fileURLWithPath: args[2])
        let current = args[3]
        let same = try BuilderUpdate.parse(published, installed: current)
        let later = try BuilderUpdate.parse(published, installed: "999.0")
        precondition(same == nil && later == nil)
        let next = try BuilderUpdate.parse(published, installed: "1.0")!
        precondition(next.version == current && next.url.lastPathComponent == archive.lastPathComponent)
        let equivalent = try BuilderUpdate.numbers("2.3.0")
        let v = try BuilderUpdate.numbers("2.3")
        let v10 = try BuilderUpdate.numbers("2.10")
        precondition(v == equivalent && v.lexicographicallyPrecedes(v10))
        let json = try JSONSerialization.jsonObject(with: published) as! [String: Any]
        for mutation in ["draft", "prerelease", "digest", "browser_download_url", "missing", "duplicate", "tag_name"] {
            var copy = json
            var assets = copy["assets"] as! [[String: Any]]
            let i = assets.firstIndex(where: { ($0["name"] as? String) == archive.lastPathComponent })!
            switch mutation {
            case "draft", "prerelease": copy[mutation] = true
            case "missing": assets.remove(at: i)
            case "duplicate": assets.append(assets[i])
            case "tag_name": copy[mutation] = "v2.10-beta1"
            default: assets[i][mutation] = "invalid"
            }
            copy["assets"] = assets
            let data = try JSONSerialization.data(withJSONObject: copy)
            do { _ = try BuilderUpdate.parse(data, installed: "1.0"); fatalError(mutation) }
            catch is BuilderUpdate.Failure { }
        }

        let fs = FileManager.default
        let temp = fs.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try fs.createDirectory(at: temp, withIntermediateDirectories: false)
        defer { try? fs.removeItem(at: temp) }
        let original = temp.appendingPathComponent("Existing.app")
        try fs.createDirectory(at: original, withIntermediateDirectories: false)
        let flag = original.appendingPathComponent("prior")
        try Data([42]).write(to: flag)
        do { try BuilderUpdate.verify(flag, candidate: next); fatalError("short read") }
        catch is BuilderUpdate.Failure { }
        let candidate = try BuilderUpdate.unpack(archive, into: temp.appendingPathComponent("staged"), candidate: next)
        try BuilderUpdate.swap(original, candidate)
        precondition(!fs.fileExists(atPath: flag.path) && fs.isExecutableFile(atPath: original.appendingPathComponent("Contents/MacOS/StarDuoBuilder").path))
        try BuilderUpdate.swap(original, candidate)
        let restored = try Data(contentsOf: flag)
        precondition(restored == Data([42]))
        print("Mac release selection, 7 refusals, SHA-256, signature, swap and rollback OK")
    }
}
