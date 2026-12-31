import Foundation

// A requested cell is a preference, not evidence about the returned endpoint.
// No URL from config or user input is a source of content servers.
enum Mainland {
    static let cells:[UInt32] = [47,46,48]
    static let alternateCell:UInt32 = 33
    static let partnerHosts:Set<String> = [
        "st.dl.eccdnx.com", "dl.steam.clngaa.com", "xz.pphimalayanrt.com"
    ]
    private static let cities:Set<String> = [
        "sha","pvg","pek","pkx","ctu","tfu","can","szx","hgh","nkg","wuh","tsn","xiy","cgo","ckg","tao","xmn"
    ]
    // A single cache<digits>-<three ASCII letters><digits> label. A matching
    // name alone never authorizes a transfer: LabRoutes also checks this run's probes.
    private static func cacheCity(_ host:String) -> String? {
        let suffix=".steamcontent.com"
        guard host.hasSuffix(suffix), host.utf8.count<80 else {return nil}
        let parts=host.dropLast(suffix.count).split(separator:"-",omittingEmptySubsequences:false)
        guard parts.count==2,parts[0].hasPrefix("cache") else {return nil}
        let city=parts[1].prefix(3)
        guard city.utf8.count==3,city.utf8.allSatisfy({(97...122).contains($0)}) else {return nil}
        for digits in [parts[0].dropFirst(5),parts[1].dropFirst(3)] {
            guard (1...6).contains(digits.utf8.count),digits.utf8.allSatisfy({(48...57).contains($0)}) else {return nil}
        }
        return String(city)
    }
    static func namedCache(_ host:String) -> Bool {
        partnerHosts.contains(host) || cities.contains(cacheCity(host) ?? "")
    }
    private static func contentHost(_ host:String) -> Bool {
        partnerHosts.contains(host) || cacheCity(host) != nil
    }
    struct Server {
        var host="", vhost="", https="", kind="", location:UInt32?
        var proxy=false, domesticClientOnly=false
        var allowed=[UInt32]()
        var declaredTLS:Bool {["mandatory","optional"].contains(https.lowercased())}
        private var permitsGame:Bool {
            !proxy && !domesticClientOnly && (allowed.isEmpty || allowed.contains(413150))
        }
        var candidate:String? {
            let target=vhost.isEmpty ? host : vhost
            guard permitsGame,
                  location.map({$0==0 || Mainland.cells.contains($0)}) ?? true,
                  Mainland.namedCache(target),host.isEmpty || Mainland.namedCache(host) else {return nil}
            // A regional CDN can omit TLS from its directory record. It must
            // pass a fresh, credential-free, system-validated HTTPS probe.
            guard declaredTLS || Mainland.partnerHosts.contains(target) else {return nil}
            return "https://"+target
        }
        var alternate:(city:String,endpoint:String)? {
            guard permitsGame,declaredTLS,kind.lowercased()=="steamcache",
                  vhost.isEmpty || vhost==host,let city=Mainland.cacheCity(host),
                  !Mainland.cities.contains(city) else {return nil}
            return (city,"https://"+host)
        }
    }
    struct List {
        private static let batchSize=8
        var count=0,unclassified=0,other=0,noTLS=0
        var candidates=[String](),alternates=[String](),selected=[String]()
        var tlsFailures=0, unreachable=0
        var initial=[String:Double]()
        // Only explicit, credential-free checks need to explain every attempted host.
        private(set) var measurements=[String:Probe]()
        var probed:Int {tlsFailures+unreachable+selected.count}
        init(_ entries:[Server]) {
            count=entries.count
            var seen=Set<String>(),cities=[String](),groups=[String:[String]]()
            for s in entries {
                if !s.declaredTLS {noTLS+=1}
                if let endpoint=s.candidate {
                    if seen.insert(endpoint).inserted {candidates.append(endpoint)}
                } else if let (city,endpoint)=s.alternate {
                    if !seen.insert(endpoint).inserted {continue}
                    if groups[city]==nil {cities.append(city)}
                    groups[city,default:[]].append(endpoint)
                } else if let id=s.location, id != 0 && !cells.contains(id) {other+=1}
                else {unclassified+=1}
            }
            // Steam often returns a dozen caches in one city before the next.
            // Spread the bounded second round across cities in directory order.
            for index in 0..<Self.batchSize {
                for city in cities {
                    guard let group=groups[city],index<group.count else {continue}
                    alternates.append(group[index])
                    if alternates.count==Self.batchSize {return}
                }
            }
        }
        mutating func test(avoiding:Set<String> = [], inspectAll:Bool = false,
                           supplement:(() async -> [Server]?)? = nil,
                           using probe:@escaping @Sendable (String) async -> Probe = { await Mainland.probe($0) }) async throws {
            measurements.removeAll()
            var delays=[String:Double](),invalid=0,failed=0
            func measure(_ pool:[String]) async throws {
                try Task.checkCancellation()
                // Don't skip a working ninth mainland cache if the first eight fail.
                var remaining=pool[...]
                while !remaining.isEmpty && (inspectAll || delays.isEmpty) {
                    let batch=remaining.prefix(Self.batchSize)
                    remaining=remaining.dropFirst(batch.count)
                    await withTaskGroup(of:(String,Probe).self){ group in
                        for endpoint in batch {group.addTask { (endpoint,await probe(endpoint)) }}
                        for await (url,result) in group {
                            if inspectAll {measurements[url]=result}
                            switch result {
                            case .ok(let delay):delays[url]=delay
                            case .tls:invalid+=1
                            case .timeout,.unreachable:failed+=1
                            }
                        }
                    }
                    try Task.checkCancellation()
                }
            }
            // During the one transfer retry, try fresh routes before returning
            // to a cache that passed HEAD but failed to deliver actual data.
            try await measure(candidates.filter{!avoiding.contains($0)})
            if inspectAll {
                try await measure(alternates)
            } else if delays.isEmpty {
                // Some directories contain only mainland partners. Ask Steam
                // once for another list only when it hasn't supplied a fallback.
                if alternates.isEmpty,let supplement,let rows=await supplement() {
                    let more=List(rows)
                    count+=more.count;noTLS+=more.noTLS;other+=more.other;unclassified+=more.unclassified
                    let fresh=more.candidates.filter{!candidates.contains($0)}
                    candidates+=fresh
                    try await measure(fresh.filter{!avoiding.contains($0)})
                    alternates=more.alternates
                }
                if delays.isEmpty {try await measure(alternates.filter{!avoiding.contains($0)})}
            }
            if delays.isEmpty && !avoiding.isEmpty {
                try await measure(candidates.filter{avoiding.contains($0)})
                if delays.isEmpty {try await measure(alternates.filter{avoiding.contains($0)})}
            }
            initial=delays;tlsFailures=invalid;unreachable=failed
            selected=(candidates+alternates).filter{delays[$0] != nil}.sorted{delays[$0]! < delays[$1]!}
        }
    }
    enum Probe:Sendable {case ok(Double),tls,timeout,unreachable}
    static func probe(_ endpoint:String) async -> Probe {
        guard let url=URL(string:endpoint+"/"),let host=url.host,contentHost(host),
              endpoint=="https://"+host,!Task.isCancelled else {return .unreachable}
        var request=URLRequest(url:url,cachePolicy:.reloadIgnoringLocalCacheData,timeoutInterval:4)
        request.httpMethod="HEAD"
        let start=ProcessInfo.processInfo.systemUptime
        do {
            let (_,reply)=try await StrictContentTransport.session.data(for:request)
            guard let r=reply as? HTTPURLResponse,r.url==url,
                  (200...399).contains(r.statusCode) || [403,404,405].contains(r.statusCode) else {return .unreachable}
            return .ok(max(0.001,ProcessInfo.processInfo.systemUptime-start))
        }catch let error as URLError where error.code == .timedOut {return .timeout}
        catch let error as URLError where (-1206 ... -1200).contains(error.code.rawValue) {return .tls}
        catch{return .unreachable}
    }
    // Manifest and chunk paths have no existing query. Preserve the supplied
    // fields but never append an initial '&' as part of the depot path.
    static func cdnQuery(_ token:String) -> String {
        if token.isEmpty || token.hasPrefix("?") {return token}
        if token.hasPrefix("&") {return "?"+token.dropFirst()}
        return "?auth="+token
    }
    static func validTransfer(_ url:URL) -> Bool {
        guard url.scheme=="https",url.port==nil,url.user==nil,url.password==nil,
              url.fragment==nil,contentHost(url.host ?? "") else{return false}
        let parts=url.pathComponents
        guard parts.count>=5,parts[1]=="depot",UInt32(parts[2]) != nil,
              URLComponents(url:url,resolvingAgainstBaseURL:false)?.percentEncodedPath==parts.dropFirst().map({"/"+$0}).joined() else{return false}
        if parts[3]=="chunk" {
            return parts.count==5 && parts[4].utf8.count==40 && parts[4].allSatisfy{$0.isHexDigit}
        }
        return parts[3]=="manifest" && (6...7).contains(parts.count) && parts[5]=="5"
            && parts.dropFirst(4).allSatisfy{UInt64($0) != nil}
    }
    // Only a redirect received over validated TLS from this specific partner.
    // Never follow to HTTP, arbitrary hosts or another depot, or copy an auth query.
    static func delivery(_ location:String,from source:URL)->URL? {
        guard validTransfer(source),source.host=="st.dl.eccdnx.com",
              let target=URLComponents(string:location),["https","http"].contains(target.scheme),
              target.host=="gstore.val.smogfly.com",target.user==nil,target.password==nil,
              target.port==nil,target.fragment==nil, target.percentEncodedPath==source.path,
              target.query==nil else{return nil}
        var safe=target;safe.scheme="https"
        return safe.url
    }
    static func json(_ data:Data) throws -> [Server] {
        guard data.count < 2_000_000,
              let root=try JSONSerialization.jsonObject(with:data) as? [String:Any],
              let records=(root["response"] as? [String:Any])?["servers"] as? [[String:Any]] else {throw DirectoryFailure(code:621)}
        func uint(_ value:Any?) -> UInt32? {
            if let number=value as? NSNumber {return UInt32(number.stringValue)}
            if let text=value as? String {return UInt32(text)}
            return nil
        }
        return records.prefix(160).compactMap{ row in
            var s=Server()
            for key in ["host","vhost"] where row[key] != nil && !(row[key] is String) {return nil}
            s.kind=row["type"] as? String ?? ""
            s.host=(row["host"] as? String)?.lowercased() ?? ""
            s.vhost=(row["vhost"] as? String)?.lowercased() ?? ""
            s.https=(row["https_support"] as? String) ?? ""
            if row["cell_id"] != nil {
                guard let id=uint(row["cell_id"]) else{return nil}
                s.location=id
            }
            for k in ["steam_china_only","use_as_proxy"] where row[k] != nil {
                guard let f=row[k] as? NSNumber, !f.boolValue else {return nil}
            }
            if let entries=row["allowed_app_ids"] {
                guard let ids=entries as? [Any] else {return nil}
                s.allowed=ids.compactMap(uint)
                if s.allowed.count != ids.count {return nil}
            }
            return s
        }
    }

    static func request(_ cell:UInt32) -> Data {
        var b=ProtobufEncoder()
        b.writeUInt32(fieldNumber:1,value:cell)
        b.writeUInt32(fieldNumber:2,value:80)
        return b.data
    }
    static func fromSession(_ bytes:Data) throws -> [Server] {
        guard bytes.count < 2_000_000 else {throw DirectoryFailure(code:621)}
        var decoder=ProtobufDecoder(bytes),out=[Server]()
        while let tag=try decoder.readTag(),out.count<160 {
            guard tag.fieldNumber==1,tag.wireType == .lengthDelimited else {try decoder.skip(wireType:tag.wireType);continue}
            var row=ProtobufDecoder(try decoder.readBytes()),s=Server()
            while let t=try row.readTag(){
                switch (t.fieldNumber,t.wireType){
                case (1,.lengthDelimited):s.kind=try row.readString()
                case (3,.varint):s.location=UInt32(clamping:try row.readVarint())
                case (7,.varint):s.domesticClientOnly=try row.readVarint() != 0
                case (8,.lengthDelimited):s.host=try row.readString().lowercased()
                case (9,.lengthDelimited):s.vhost=try row.readString().lowercased()
                case (10,.varint):s.proxy=try row.readVarint() != 0
                case (12,.lengthDelimited):s.https=try row.readString()
                case (13,.varint):s.allowed.append(UInt32(clamping:try row.readVarint()))
                case (13,.lengthDelimited):
                    var ids=ProtobufDecoder(try row.readBytes())
                    while !ids.isAtEnd {s.allowed.append(UInt32(clamping:try ids.readVarint()))}
                case (1, _),(3, _),(7, _),(8, _),(9, _),(10, _),(12, _),(13,_):throw DirectoryFailure(code:621)
                default:try row.skip(wireType:t.wireType)
                }
            }
            out.append(s)
        }
        return out
    }
    static func directories() async -> [Server]? {
        await withTaskGroup(of:[Server]?.self){ group in
            for cell in cells {
                group.addTask {try? await web(StrictContentTransport.session,cell:cell)}
            }
            var found=false,all=[Server]()
            for await result in group {
                if let rows=result {found=true;all.append(contentsOf:rows)}
            }
            return found ? all : nil
        }
    }
    static func web(_ transport:URLSession,cell:UInt32) async throws -> [Server] {
        guard cells.contains(cell) || cell==alternateCell else {throw DirectoryFailure(code:621)}
        let url=URL(string:"https://api.steampowered.com/IContentServerDirectoryService/GetServersForSteamPipe/v1/?cell_id=\(cell)&max_servers=80")!
        let request=URLRequest(url:url,cachePolicy:.reloadIgnoringLocalCacheData,timeoutInterval:9)
        let (data,reply)=try await transport.data(for:request)
        guard let http=reply as? HTTPURLResponse,reply.url==url else{throw DirectoryFailure(code:621)}
        guard http.statusCode==200 else{throw DirectoryFailure(code:Int32(http.statusCode))}
        return try json(data)
    }
}

// Do not allow the authorized manifest or chunk request to redirect elsewhere.
final class StrictContentTransport:NSObject,URLSessionTaskDelegate,@unchecked Sendable {
    func urlSession(_ session:URLSession,task:URLSessionTask,willPerformHTTPRedirection response:HTTPURLResponse,
                    newRequest request:URLRequest,completionHandler:@escaping (URLRequest?)->Void){completionHandler(nil)}
    static let session:URLSession={
        let config=URLSessionConfiguration.ephemeral
        config.httpCookieStorage=nil;config.httpShouldSetCookies=false;config.urlCache=nil;config.urlCredentialStorage=nil
        config.httpMaximumConnectionsPerHost=6
        config.timeoutIntervalForResource=120
        return URLSession(configuration:config,delegate:StrictContentTransport(),delegateQueue:nil)
    }()
}
