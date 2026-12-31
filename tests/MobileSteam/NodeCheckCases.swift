import Foundation

@main struct NodeCheckCases {
    static let local="st.dl.eccdnx.com", remote="cache3-hkg1.steamcontent.com"
    static let partner="dl.steam.clngaa.com"
    static func server(_ host:String) -> Mainland.Server {
        Mainland.Server(host:host,https:"mandatory",kind:"SteamCache")
    }
    static func main() async throws {
        let (list,report)=try await NodeCheck.run(fetch:{ cell in
            if cell==46 {throw URLError(.timedOut)}
            if cell==33 {return [server(remote),server(remote),server("cache7-tyo1.steamcontent.com")]}
            return [server(local),server(partner),server("xz.pphimalayanrt.com"),
                    server("cache1-pek1.steamcontent.com"),server("cache1-hkg1.steamcontent.com/path")]
        },probe:{ url in
            switch url {
            case "https://"+local:return .ok(0.058)
            case "https://"+partner:return .tls
            case "https://xz.pphimalayanrt.com":return .timeout
            case "https://cache1-pek1.steamcontent.com":return .ok(0.034)
            case "https://"+remote:return .ok(0.011)
            case "https://cache7-tyo1.steamcontent.com":return .unreachable
            default:preconditionFailure("unexpected endpoint")
            }
        })
        precondition(list.count==13 && list.probed==6 && list.selected.count==3 && list.tlsFailures==1)
        precondition(report.directoryError == -1001 && report.failedQueries==1 && report.receivedDirectory && !report.knownOnly)
        let rows=report.rows
        precondition(rows.map(\.ms)==[34,58,0,0,11,0] && rows[1].host==local)
        precondition(rows.map(\.state)==["ok","ok","tls","timeout","ok","failed"])
        precondition(rows.filter(\.backup).count==2 && rows[4].host==remote)
        let json=try JSONSerialization.jsonObject(with:JSONEncoder().encode(report)) as! [String:Any]
        let decoded=json["rows"] as! [[String:Any]]
        precondition(decoded.count==6 && decoded.allSatisfy{Set($0.keys)==["host","backup","state","ms"]})
        let routes=LabRoutes()
        routes.configured(list,forDownload:false)
        precondition(routes.snapshot().0.candidates==3)
        let content=URL(string:"https://"+remote+"/depot/413151/chunk/"+String(repeating:"a",count:40))!
        precondition(!routes.approved(content))

        let (offline,timeout)=try await NodeCheck.run(fetch:{ _ in throw URLError(.timedOut) },probe:{ url in
            precondition(Mainland.partnerHosts.contains(String(url.dropFirst(8))))
            return url=="https://"+local ? .ok(0.03) : .tls
        })
        precondition(!timeout.receivedDirectory && timeout.knownOnly && timeout.directoryError == -1001)
        precondition(Set(timeout.rows.map(\.host))==Mainland.partnerHosts && timeout.rows.first?.ms==30)
        precondition(offline.count==0 && offline.probed==0 && offline.selected.isEmpty)
        routes.configured(offline,forDownload:false)
        precondition(routes.snapshot().0.candidates==0 && routes.snapshot().0.offered==0)
        // A valid empty directory and a fully filtered directory must not
        // leave the results panel blank or offer a built-in host for download.
        for filtered in [false,true] {
            let (live,empty)=try await NodeCheck.run(fetch:{cell in
                if filtered && cell==46 {throw URLError(.timedOut)}
                return filtered ? [server("cache1-hkg1.steamcontent.com/path")] : []
            },probe:{url in
                precondition(Mainland.partnerHosts.contains(String(url.dropFirst(8))))
                return .ok(0.021)
            })
            precondition(empty.receivedDirectory && empty.knownOnly && empty.rows.count==3)
            precondition(empty.directoryError==(filtered ? -1001 : 0))
            precondition(live.count==(filtered ? 3 : 0) && live.selected.isEmpty && live.probed==0)
            routes.configured(live,forDownload:false)
            precondition(routes.snapshot().0.candidates==0 && !routes.approved(content))
        }
        let (_,remoteOnly)=try await NodeCheck.run(fetch:{_ in [server(remote)]},probe:{_ in .ok(0.017)})
        precondition(!remoteOnly.knownOnly && remoteOnly.rows.map(\.host)==[remote])
        let (bad,blocked)=try await NodeCheck.run(fetch:{ _ in [server(local)] },probe:{ _ in .tls })
        precondition(bad.selected.isEmpty && !blocked.knownOnly && blocked.rows.count==1 && blocked.rows[0].state=="tls")
        let (_,fresh)=try await NodeCheck.run(fetch:{ _ in [server(local)] },probe:{ _ in .ok(0.0004) })
        precondition(fresh.rows.count==1 && fresh.rows[0].state=="ok" && fresh.rows[0].ms==1)
        let (many,more)=try await NodeCheck.run(fetch:{ _ in
            (1...10).map{server("cache\($0)-sha1.steamcontent.com")}
        },probe:{ _ in .ok(0.1) })
        precondition(many.probed==10 && more.rows.count==10)
        let job=Task {
            try await NodeCheck.run(fetch:{_ in [server(local)]},probe:{_ in
                try? await Task.sleep(nanoseconds:500_000_000)
                return .timeout
            })
        }
        job.cancel()
        do {_ = try await job.value;preconditionFailure()}catch is CancellationError{}
        print("PASS diagnostic list, grouping, timeout, TLS, cancellation, isolation and retry")
        if CommandLine.arguments.contains("--live") {
            let (_,now)=try await NodeCheck.run()
            print("Live HTTPS",now.rows.count,"queries failed",now.failedQueries)
            for r in now.rows {print(r.backup ? "backup" : "mainland",r.host,r.state,r.ms)}
        }
    }
}
