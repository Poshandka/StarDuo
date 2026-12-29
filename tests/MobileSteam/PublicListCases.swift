import Foundation
@main struct DirectoryCases {
    static func main() throws {
        let addr=["other.example.com:443","valve.test@bad.steamserver.net:443",
            "a.steamserver.net:27018","a.steamserver.net:443","dup.steamserver.net:21",
            "a.steamserver.net:443","a.steamserver.net.bad:443","a.steamserver.net:0","bad..steamserver.net:443"]
        let raw=try JSONSerialization.data(withJSONObject:["response":["serverlist":addr.map {["endpoint":$0,"unknown":"omit"]}]])
        guard let clean=PublicDirectory.sanitize(raw) else {fatalError("unexpectedly empty")}
        let text=String(decoding:clean,as:UTF8.self)
        precondition(!text.contains("unknown") && !text.contains("bad") && !text.contains("example"))
        precondition(text.components(separatedBy:"endpoint").count==3)
        precondition(text.range(of:"443")!.lowerBound < text.range(of:"27018")!.lowerBound)
        precondition(PublicDirectory.sanitize(Data("{}".utf8))==nil)
        precondition(PublicDirectory.sanitize(Data(repeating:0,count:2_000_001))==nil)
        print("PASS: DNS suffixes and ports, no new payload fields, duplicate suppression and 443 priority")
    }
}
