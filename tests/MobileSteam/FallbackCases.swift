import Foundation

// Public-shaped fixtures only. No directory lookup, login or transfer is performed.
@main struct FallbackCases {
    static let local="cache2-xmn1.steamcontent.com"
    static let remote="cache1-hkg1.steamcontent.com"
    static let first="https://"+local,second="https://"+remote
    static let chunk="/depot/413151/chunk/"+String(repeating:"b",count:40)
    static let manifest="/depot/413151/manifest/12345/5/112233?auth=dummy"

    static func web(_ rows:[[String:Any]]) throws -> [Mainland.Server] {
        try Mainland.json(JSONSerialization.data(withJSONObject:["response":["servers":rows]]))
    }
    static func noLookup() async -> [Mainland.Server]? {
        preconditionFailure("Unexpected extra directory request")
    }
    static func reply(_ url:URL,_ status:Int,location:String?=nil) -> (Data,URLResponse) {
        (Data(),HTTPURLResponse(url:url,statusCode:status,httpVersion:nil,
                                headerFields:location.map{["Location":$0]})!)
    }

    static func main() async throws {
        // Three copies of a directory grouped by city, with no mainland records.
        var grouped=[[String:Any]]()
        for (city,cell,n) in [("hkg1",33,12),("tyo3",32,10),("sgp1",35,9)] {
            for index in 1...n {
                let host="cache\(index)-\(city).steamcontent.com"
                grouped.append(["type":"SteamCache","host":host,"vhost":host,"cell_id":cell,"https_support":"mandatory"])
            }
        }
        let rows=try web(grouped+grouped+grouped)
        let route=LabRoutes()
        let live=try await route.select(rows,supplement:noLookup,using:{ endpoint in
            endpoint.contains("-hkg") ? .unreachable : .ok(0.2)
        })
        precondition(live.count==93 && live.candidates.isEmpty && live.probed==8 && live.unreachable==3)
        precondition(Set(live.alternates).count==8 && live.selected.count==5)
        precondition(live.selected.first=="https://cache1-tyo3.steamcontent.com")
        precondition(route.approved(URL(string:live.selected[0]+chunk)!))
        precondition(route.approved(URL(string:live.selected[0]+manifest)!))
        precondition(!route.approved(URL(string:second+chunk)!))
        precondition(!route.approved(URL(string:"https://cache10-tyo3.steamcontent.com"+manifest)!))
        precondition(!route.approved(URL(string:live.selected[0]+"/other")!))

        // The session directory must identify exactly the same kind of server.
        var row=ProtobufEncoder(),outer=ProtobufEncoder()
        row.writeString(fieldNumber:1,value:"SteamCache")
        row.writeUInt32(fieldNumber:3,value:33)
        row.writeString(fieldNumber:8,value:remote.uppercased())
        row.writeString(fieldNumber:12,value:"optional")
        row.writeUInt32(fieldNumber:13,value:413150)
        outer.writeSubmessage(fieldNumber:1,value:row.data)
        let cm=try Mainland.fromSession(outer.data)
        precondition(Mainland.List(cm+rows.prefix(1)).alternates==[second])

        let bad:[[String:Any]]=[
            ["type":"CDN"],["type":""],["https_support":"unavailable"],["vhost":local],["vhost":true],
            ["use_as_proxy":true],["steam_china_only":true],["allowed_app_ids":[42]],["allowed_app_ids":["bad"]],
            ["host":remote+".invalid"],["host":"cache1-hkg1.steamcontent.com:443"],
            ["host":"cache1-hkg1.other.steamcontent.com"],["host":"cache1-hk1.steamcontent.com"],
            ["host":"cache1-hkg1.steamcontent.com@evil.test"],["host":"cache1-hk31.steamcontent.com"],
            ["host":"cache1-hkg1.steamcontent.com/other"],["host":"cdn.steamcontent.com"]
        ]
        for fields in bad {
            var raw=grouped[0]
            if fields["host"] != nil {raw.removeValue(forKey:"vhost")}
            let denied=Mainland.List(try web([raw.merging(fields){ _,new in new }]))
            precondition(denied.candidates.isEmpty && denied.alternates.isEmpty)
        }

        let primary=try web([["host":local,"cell_id":47,"https_support":"mandatory"]])
        let mixed=cm+primary
        let preferred=try await route.select(mixed,supplement:noLookup,using:{ endpoint in
            precondition(endpoint==first)
            return .ok(0.4)
        })
        precondition(preferred.selected==[first] && preferred.probed==1)
        precondition(!route.approved(URL(string:second+chunk)!))
        let busy=try web((1...8).map{["host":"cache\($0)-sha1.steamcontent.com","https_support":"mandatory"]})
        let ninth=try await route.select(busy+mixed,supplement:noLookup,using:{ endpoint in
            precondition(endpoint != second)
            return endpoint==first ? .ok(0.3) : .unreachable
        })
        precondition(ninth.selected==[first] && ninth.probed==9)
        let recovered=try await route.select(mixed,supplement:noLookup,using:{$0==first ? .tls : .ok(0.1)})
        precondition(recovered.selected==[second] && recovered.probed==2 && recovered.tlsFailures==1)
        precondition(route.snapshot().0.probes==2 && route.snapshot().0.candidates==1)
        let split=try await route.select(primary,supplement:{cm},using:{$0==first ? .unreachable : .ok(0.2)})
        precondition(split.selected==[second] && split.count==2 && split.probed==2)
        let none=try await route.select(mixed,supplement:noLookup,using:{_ in .tls})
        precondition(none.selected.isEmpty && none.probed==2 && route.snapshot().0.firstMs==0)
        precondition(!route.approved(URL(string:second+manifest)!))
        let cancelled=Task {
            try await route.select(primary,supplement:noLookup,using:{_ in
                try? await Task.sleep(nanoseconds:1_000_000_000)
                return .unreachable
            })
        }
        cancelled.cancel()
        do {_ = try await cancelled.value;preconditionFailure()} catch is CancellationError {}

        // A HEAD success is not proof the manifest/chunk request will work.
        // Only an exhausted, retryable data path changes the next selection.
        let url=URL(string:first+manifest)!
        _ = try await route.select(mixed,supplement:noLookup,using:{_ in .ok(0.1)})
        precondition(Mainland.cdnQuery("").isEmpty)
        for token in ["dummy","?auth=dummy","&auth=dummy"] {
            let query=Mainland.cdnQuery(token)
            precondition(query=="?auth=dummy" && route.approved(URL(string:first+chunk+query)!))
        }
        precondition(Mainland.cdnQuery("&auth=abc%2F&x=2")=="?auth=abc%2F&x=2")
        precondition(!route.approved(URL(string:first+chunk+"&auth=dummy")!))
        do {
            _ = try await route.fetch(url,timeout:12) { request in
                precondition(request.url==url && request.timeoutInterval==12)
                throw URLError(.timedOut)
            }
            preconditionFailure()
        } catch let e as URLError {precondition(e.code == .timedOut)}
        let retry=try await route.select(mixed,supplement:noLookup,using:{_ in .ok(0.1)})
        precondition(retry.selected==[second] && !route.approved(url))
        do {
            _ = try await route.fetch(url,timeout:12){_ in preconditionFailure()}
            preconditionFailure()
        } catch let e as DirectoryFailure {precondition(e.code==620)}
        let alternateURL=URL(string:second+chunk)!
        do {
            _ = try await route.fetch(alternateURL,timeout:8){_ in reply(alternateURL,302,location:first+chunk)}
            preconditionFailure()
        } catch let e as DirectoryFailure {precondition(e.code==622)}
        _ = try await route.select(mixed,supplement:noLookup,using:{_ in .ok(0.1)})
        _ = try await route.fetch(url,timeout:12){_ in reply(url,403)}
        let refused=try await route.select(mixed,supplement:noLookup,using:{_ in .ok(0.1)})
        precondition(refused.selected==[first])
        _ = try await route.fetch(url,timeout:12){_ in reply(url,503)}
        let exhausted=try await route.select(mixed,supplement:noLookup,using:{$0==second ? .unreachable : .ok(0.2)})
        precondition(exhausted.selected==[first] && exhausted.probed==2)
        _ = try await route.fetch(url,timeout:12){_ in reply(url,503)}
        route.reset()
        let next=try await route.select(mixed,supplement:noLookup,using:{_ in .ok(0.1)})
        precondition(next.selected==[first] && next.probed==1)
        print("PASS mainland first, 93-row fallback, HTTPS, directory restrictions, cancellation and transport recovery")
    }
}
