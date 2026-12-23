// Arguments: release metadata JSON, the matching public DMG and the version.
// Mounts only verified test images. All replacements use a disposable app.
import Foundation
import CryptoKit

@main struct CheckBuilderUpdates {
    @MainActor static func main() async throws {
        let args = CommandLine.arguments
        let published = try Data(contentsOf: URL(fileURLWithPath: args[1]))
        let archive = URL(fileURLWithPath: args[2])
        let current = args[3]
        let same = try BuilderUpdate.parse(published, installed: current)
        let later = try BuilderUpdate.parse(published, installed: "999.0")
        precondition(same == nil && later == nil)
        let next = try BuilderUpdate.parse(published, installed: "1.0")!
        precondition(next.version == current && next.url.lastPathComponent == archive.lastPathComponent)
        precondition(next.url.pathExtension == "dmg")
        let equivalent = try BuilderUpdate.numbers("2.3.0")
        let v = try BuilderUpdate.numbers("2.3")
        let v10 = try BuilderUpdate.numbers("2.10")
        precondition(v == equivalent && v.lexicographicallyPrecedes(v10))
        let json = try JSONSerialization.jsonObject(with: published) as! [String: Any]
        for mutation in ["draft", "prerelease", "digest", "browser_download_url", "missing", "duplicate", "tag_name",
                         "zip-only", "state", "negative", "oversized"] {
            var copy = json
            var assets = copy["assets"] as! [[String: Any]]
            let i = assets.firstIndex(where: { ($0["name"] as? String) == archive.lastPathComponent })!
            switch mutation {
            case "draft", "prerelease": copy[mutation] = true
            case "missing": assets.remove(at: i)
            case "duplicate": assets.append(assets[i])
            case "tag_name": copy[mutation] = "v2.10-beta1"
            case "zip-only":
                let zip = next.url.deletingPathExtension().appendingPathExtension("zip")
                assets[i]["name"] = zip.lastPathComponent
                assets[i]["browser_download_url"] = zip.absoluteString
            case "oversized": assets[i]["size"] = 536_870_913
            case "negative": assets[i]["size"] = -1
            default: assets[i][mutation] = "invalid"
            }
            copy["assets"] = assets
            let data = try JSONSerialization.data(withJSONObject: copy)
            do { _ = try BuilderUpdate.parse(data, installed: "1.0"); fatalError(mutation) }
            catch is BuilderUpdate.Failure { }
        }

        let hash = "sha256:" + next.sha256
        let link = "<a href=\"\(next.url.path)\">DMG</a>"
        let label = "Copy to clipboard digest for " + archive.lastPathComponent
        let button = "<clipboard-copy aria-label=\"\(label)\" value=\"\(hash)\"></clipboard-copy>"
        let row = "<li>\(link)<span>\(hash)</span>\(button)</li>"
        let digest = try BuilderUpdate.publishedDigest(Data(row.utf8), version: current)
        precondition(digest == hash)
        for invalid in [row + row, row.replacingOccurrences(of: label, with: "different"),
                        row.replacingOccurrences(of: link, with: link + "</li><li>"),
                        row.replacingOccurrences(of: button, with: button + button),
                        row.replacingOccurrences(of: "<span>\(hash)", with: "<span>other")] {
            do { _ = try BuilderUpdate.publishedDigest(Data(invalid.utf8), version: current); fatalError("ambiguous digest") }
            catch is BuilderUpdate.Failure { }
        }

        let fs = FileManager.default
        let temp = fs.temporaryDirectory.appendingPathComponent("StarDuo 测试 " + UUID().uuidString)
        try fs.createDirectory(at: temp, withIntermediateDirectories: false)
        defer { try? fs.removeItem(at: temp) }
        let original = temp.appendingPathComponent("Existing.app")
        try fs.createDirectory(at: original, withIntermediateDirectories: false)
        let flag = original.appendingPathComponent("prior")
        try Data([42]).write(to: flag)
        let other = temp.appendingPathComponent("Unrelated")
        try Data([37]).write(to: other)
        do { try BuilderUpdate.verify(flag, candidate: next); fatalError("short read") }
        catch is BuilderUpdate.Failure { }

        for test in ["changed", "wrong-version", "moved", "failed-launch"] {
            let file = temp.appendingPathComponent("download")
            try fs.copyItem(at: archive, to: file)
            if test == "changed" {
                let handle = try FileHandle(forWritingTo: file)
                let first = try Data(contentsOf: archive, options: .mappedIfSafe)[0]
                try handle.write(contentsOf: Data([first ^ 1]))
                try handle.close()
            }
            let target = BuilderUpdate.Candidate(version: test == "wrong-version" ? "999.1" : current,
                                                 summary: "", url: next.url, size: next.size, sha256: next.sha256)
            let identity = try (test == "moved" ? other : original)
                .resourceValues(forKeys: [.fileResourceIdentifierKey]).fileResourceIdentifier!
            var launched = false
            do {
                try await BuilderUpdate.apply(file, candidate: target, over: original, identity: identity) { app in
                    launched = true
                    precondition(!fs.fileExists(atPath: flag.path))
                    precondition(fs.isExecutableFile(atPath: app.appendingPathComponent("Contents/MacOS/StarDuoBuilder").path))
                    throw CocoaError(.executableLoad)
                }
                fatalError("should not complete")
            } catch let error as BuilderUpdate.Failure {
                let expected = ["changed": "校验失败", "wrong-version": "系统要求不匹配",
                                "moved": "安装位置", "failed-launch": "已恢复原版"]
                precondition(error.message.contains(expected[test]!), error.message)
            }
            precondition(launched == (test == "failed-launch"))
            let restored = try Data(contentsOf: flag)
            let entries = try fs.contentsOfDirectory(atPath: temp.path)
            precondition(restored == Data([42]) && Set(entries) == ["Existing.app", "Unrelated"])
            print("Mac DMG \(test) OK")
        }
        // A link half-way through a directory walk used to leave the image busy.
        // Even a DMG with the right outer digest must be rejected and detached.
        let root = temp.appendingPathComponent("source")
        let resources = root.appendingPathComponent("StarDuo Builder.app/Contents/Resources")
        try fs.createDirectory(at: resources, withIntermediateDirectories: true)
        try fs.createSymbolicLink(atPath: resources.appendingPathComponent("link").path, withDestinationPath: "/Applications")
        let image = temp.appendingPathComponent("linked.dmg")
        let name = "StarDuo-Test-" + UUID().uuidString
        let tool = Process()
        tool.executableURL = URL(fileURLWithPath: "/usr/bin/hdiutil")
        tool.arguments = ["create", "-srcfolder", root.path, "-fs", "HFS+", "-volname", name, "-format", "UDZO", image.path]
        tool.standardOutput = FileHandle.nullDevice
        try tool.run()
        tool.waitUntilExit()
        precondition(tool.terminationStatus == 0)
        let bytes = try Data(contentsOf: image)
        let sha = SHA256.hash(data: bytes).map { String(format: "%02x", $0) }.joined()
        let linked = BuilderUpdate.Candidate(version: current, summary: "", url: next.url, size: bytes.count, sha256: sha)
        do {
            _ = try BuilderUpdate.unpack(image, into: temp, candidate: linked)
            fatalError("accepted a link inside the application")
        } catch let error as BuilderUpdate.Failure {
            precondition(error.message.contains("不完整"), error.message)
        }
        precondition(!fs.fileExists(atPath: "/Volumes/" + name))
        print("Mac DMG selection, 11 refusals, published digest, verification, swap and launch rollback OK")
    }
}
