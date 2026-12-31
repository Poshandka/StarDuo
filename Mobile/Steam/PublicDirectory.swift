import Foundation

// Only a minimal, bounded list of public endpoints survives a launch.
// No CM login, authorization or content data is cached here.
enum PublicDirectory {
    private static let key = "lab.cm.public.v1"
    private static let timeKey = key+".time"
    private static let source="https://api.steampowered.com/ISteamDirectory/GetCMListForConnect/v1/"
    private static func endpoints(_ raw:Data) -> [String]? {
        guard raw.count<=2_000_000,let root=try? JSONSerialization.jsonObject(with:raw) as? [String:Any],
              let records=(root["response"] as? [String:Any])?["serverlist"] as? [[String:Any]] else {return nil}
        var primary=[String](),other=[String]()
        var seen=Set<String>()
        for row in records.prefix(128) {
            guard let addr=(row["endpoint"] as? String)?.lowercased() else {continue}
            let parts=addr.split(separator:":",omittingEmptySubsequences:false)
            guard parts.count==2,let port=UInt16(parts[1]), port==443 || (27015...27050).contains(Int(port)) else {continue}
            let domain=String(parts[0])
            guard domain.hasSuffix(".steamserver.net") || domain.hasSuffix(".steampowered.com"),
                  domain.utf8.count<254,domain.split(separator:".",omittingEmptySubsequences:false).allSatisfy({l in
                      l.count>0 && l.count<=63 && l.first != "-" && l.last != "-" &&
                      l.utf8.allSatisfy{(97...122).contains($0) || (48...57).contains($0) || $0==45}
                  }), seen.insert(addr).inserted else {continue}
            if port==443 {primary.append(addr)}else{other.append(addr)}
        }
        guard !seen.isEmpty else {return nil}
        return primary+other
    }
    private static func encode(_ servers: [String]) -> Data? {
        try? JSONSerialization.data(withJSONObject:["response":["serverlist":servers.map{["endpoint":$0]}]])
    }
    static func sanitize(_ raw:Data) -> Data? {
        endpoints(raw).flatMap(encode)
    }

    // Bootstrap a fresh install even when the directory Web API itself times out.
    // DNS names from GetCMListForConnect, never IPs or third-party relays.
    static func qrServers() -> [String] {
        let bootstrap = ["cmp2-ams1.steamserver.net:443", "ext2-par1.steamserver.net:443",
                         "ext1-par1.steamserver.net:443"]
        let recent = read(URL(string:source), ageLimit:24*3600).flatMap { endpoints($0.0) } ?? []
        return (recent + bootstrap.filter { !recent.contains($0) }).filter { $0.hasSuffix(":443") }
    }

    // Pass only public endpoints into the new authenticated session. No global override
    // or refresh of the directory cache's age. Each connection retains its own list.
    @TaskLocal static var preferred: [String] = []
    static func fromQR(_ url: URL?) -> (Data, URLResponse)? {
        guard !preferred.isEmpty, let url, url.absoluteString.hasPrefix(source),
              let raw = encode(preferred), let clean = sanitize(raw),
              let reply = HTTPURLResponse(url:url,statusCode:200,httpVersion:nil,headerFields:nil)
        else { return nil }
        return (clean, reply)
    }
    static func remember(_ clean:Data){
        UserDefaults.standard.set(clean,forKey:key)
        UserDefaults.standard.set(Date().timeIntervalSince1970,forKey:timeKey)
    }
    static func read(_ url:URL?,ageLimit:Double) -> (Data,URLResponse)? {
        let age=Date().timeIntervalSince1970-UserDefaults.standard.double(forKey:timeKey)
        guard age>=0, age<=ageLimit,let url,url.absoluteString.hasPrefix(source),
              let data=UserDefaults.standard.data(forKey:key),let clean=sanitize(data),
              let reply=HTTPURLResponse(url:url,statusCode:200,httpVersion:nil,headerFields:nil) else {return nil}
        return (clean,reply)
    }
}
