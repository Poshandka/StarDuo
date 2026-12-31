import Foundation

// Read-only, in-memory results. Download discovery must always obtain its own
// authenticated directory and may never take an endpoint from the UI.
struct NodeCheck: Encodable {
    struct Row: Encodable {
        let host: String
        let backup: Bool
        let state: String
        let ms: Int
    }
    let rows: [Row]
    let directoryError: Int32
    let failedQueries: Int
    let receivedDirectory: Bool
    let knownOnly: Bool

    static func run(
        fetch: @escaping @Sendable (UInt32) async throws -> [Mainland.Server] = {
            try await Mainland.web(StrictContentTransport.session,cell:$0)
        },
        probe: @escaping @Sendable (String) async -> Mainland.Probe = {await Mainland.probe($0)}
    ) async throws -> (Mainland.List,NodeCheck) {
        // Include the alternate region even on a healthy connection. Keep directory
        // order stable across runs, regardless of which GET finishes first.
        let cells=Mainland.cells+[Mainland.alternateCell]
        var found=[UInt32:[Mainland.Server]](), errors=[UInt32:Int32]()
        try Task.checkCancellation()
        await withTaskGroup(of:(UInt32,[Mainland.Server]?,Int32).self) { group in
            for cell in cells {
                group.addTask {
                    do {return (cell,try await fetch(cell),0)}
                    catch {return (cell,nil,LabNetwork.diagnostic(error))}
                }
            }
            for await (cell,entries,code) in group {
                if let entries { found[cell]=entries }
                else { errors[cell] = code == 0 ? 621 : code }
            }
        }
        try Task.checkCancellation()
        // When the directory fails or supplies no eligible nodes, test three
        // built-in HTTPS partners for diagnostics. Never publish these as offers
        // or candidate counts and never infer permission to download from them.
        let live=Mainland.List(cells.flatMap {found[$0] ?? []})
        let knownOnly=live.candidates.isEmpty && live.alternates.isEmpty
        var list=knownOnly
            ? Mainland.List(Mainland.partnerHosts.sorted().map{Mainland.Server(host:$0)})
            : live
        try await list.test(inspectAll:true,using:probe)
        try Task.checkCancellation()
        func makeRows(_ pool:[String], backup:Bool) -> [Row] {
            pool.compactMap { endpoint -> Row? in
                guard let check=list.measurements[endpoint],
                      let host=URL(string:endpoint)?.host else {return nil}
                let state:String, ms:Int
                switch check {
                case .ok(let delay): state="ok";ms=max(1,Int((delay*1000).rounded()))
                case .timeout: state="timeout";ms=0
                case .tls: state="tls";ms=0
                case .unreachable: state="failed";ms=0
                }
                return Row(host:host,backup:backup,state:state,ms:ms)
            }.sorted { a,b in
                if (a.ms>0) != (b.ms>0) {return a.ms>0}
                return a.ms==b.ms ? a.host<b.host : a.ms<b.ms
            }
        }
        let rows=makeRows(list.candidates,backup:false)+makeRows(list.alternates,backup:true)
        return (knownOnly ? live : list,NodeCheck(rows:rows,directoryError:cells.compactMap{errors[$0]}.first ?? 0,
                              failedQueries:errors.count,receivedDirectory:!found.isEmpty,knownOnly:knownOnly))
    }
}
