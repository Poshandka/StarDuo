import Foundation

// A requested cell is a preference, not evidence about the returned endpoint.
// No URL from config or user input is a source of content servers.
enum Mainland {
    static let cells:[UInt32] = [47,46,48]
    static let partnerHosts:Set<String> = [
        "st.dl.eccdnx.com", "dl.steam.clngaa.com", "xz.pphimalayanrt.com"
    ]
    static func namedCache(_ host:String) -> Bool {
        if partnerHosts.contains(host) {return true}
        let suffix=".steamcontent.com"
        guard host.hasSuffix(suffix), host.utf8.count<80 else {return false}
        let parts=host.dropLast(suffix.count).split(separator:"-",omittingEmptySubsequences:false)
        guard parts.count==2,parts[0].hasPrefix("cache"),
              ["sha","pvg","pek","pkx","ctu","tfu","can","szx","hgh","nkg","wuh","tsn","xiy","cgo","ckg","tao","xmn"].contains(String(parts[1].prefix(3))) else {return false}
        return [parts[0].dropFirst(5),parts[1].dropFirst(3)].allSatisfy {
            !$0.isEmpty && $0.utf8.count<=6 && $0.utf8.allSatisfy{(48...57).contains($0)}
        }
    }
    struct Server {
        var host="", vhost="", https="", location:UInt32?
        var proxy=false, domesticClientOnly=false
        var allowed=[UInt32]()
        var declaredTLS:Bool {["mandatory","optional"].contains(https.lowercased())}
        var candidate:String? {
            let target=vhost.isEmpty ? host : vhost
            guard !proxy,!domesticClientOnly,allowed.isEmpty || allowed.contains(413150),
                  location.map({$0==0 || Mainland.cells.contains($0)}) ?? true,
                  Mainland.namedCache(target),host.isEmpty || Mainland.namedCache(host) else {return nil}
            // A regional CDN can omit TLS from its directory record. It must
            // pass a fresh, credential-free, system-validated HTTPS probe.
            guard declaredTLS || Mainland.partnerHosts.contains(target) else {return nil}
            return "https://"+target
        }
    }
    struct List {
        var count=0,unclassified=0,other=0,noTLS=0
        var candidates=[String](),selected=[String]()
        var tlsFailures=0, unreachable=0
        var initial=[String:Double]()
        init(_ entries:[Server]) {
            count=entries.count
            for s in entries {
                if !s.declaredTLS {noTLS+=1}
                if let endpoint=s.candidate {
                    if !candidates.contains(endpoint) {candidates.append(endpoint)}
                } else if let id=s.location, id != 0 && !cells.contains(id) {other+=1}
                else {unclassified+=1}
            }
            candidates=Array(candidates.prefix(8))
        }
        mutating func test(using probe:@escaping @Sendable (String) async -> Probe = { await Mainland.probe($0) }) async throws {
            let pool=candidates
            var delays=[String:Double](),invalid=0,failed=0
            await withTaskGroup(of:(String,Probe).self){ group in
                for endpoint in pool {group.addTask { (endpoint,await probe(endpoint)) }}
                for await (url,result) in group {
                    switch result {
                    case .ok(let delay):delays[url]=delay
                    case .tls:invalid+=1
                    case .unreachable:failed+=1
                    }
                }
            }
            try Task.checkCancellation()
            initial=delays;tlsFailures=invalid;unreachable=failed
            selected=pool.filter{delays[$0] != nil}.sorted{delays[$0]! < delays[$1]!}
        }
    }
    enum Probe:Sendable {case ok(Double),tls,unreachable}
    static func probe(_ endpoint:String) async -> Probe {
        guard let url=URL(string:endpoint+"/"),let host=url.host,namedCache(host),
              endpoint=="https://"+host,!Task.isCancelled else {return .unreachable}
        var request=URLRequest(url:url,cachePolicy:.reloadIgnoringLocalCacheData,timeoutInterval:4)
        request.httpMethod="HEAD"
        let start=ProcessInfo.processInfo.systemUptime
        do {
            let (_,reply)=try await StrictContentTransport.session.data(for:request)
            guard let r=reply as? HTTPURLResponse,r.url==url,
                  (200...399).contains(r.statusCode) || [403,404,405].contains(r.statusCode) else {return .unreachable}
            return .ok(max(0.001,ProcessInfo.processInfo.systemUptime-start))
        }catch let error as URLError where (-1206 ... -1200).contains(error.code.rawValue) {return .tls}
        catch{return .unreachable}
    }
    static func validTransfer(_ url:URL) -> Bool {
        guard url.scheme=="https",url.port==nil,url.user==nil,url.password==nil,
              url.fragment==nil,namedCache(url.host ?? "") else{return false}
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
                case (3, _),(7, _),(8, _),(9, _),(10, _),(12, _),(13,_):throw DirectoryFailure(code:621)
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
        guard cells.contains(cell) else {throw DirectoryFailure(code:621)}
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
