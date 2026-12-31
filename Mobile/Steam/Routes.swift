import Foundation

// Measurement is scoped to one download. Do not persist hosts, paths or logins.
final class LabRoutes: @unchecked Sendable {
    static let shared=LabRoutes()
    struct Counters {
        var offered=0,noTLS=0,unclassified=0,other=0,candidates=0,probes=0,tlsFailures=0
        var completed=0,failed=0,timeouts=0,used=0,recoveries=0,changes=0,firstMs=0
        var lastError=0,redirects=0,longestMs=0,elapsedMs=0
        var bytes:UInt64=0
    }
    struct Host {
        var cost=0.0,samples=0,busy=0
        var until=0.0,strikes=0
    }
    private let lock=NSLock()
    private var stats=Counters()
    private var ranks=[String:Host]()
    private var visited=Set<String>()
    private var unavailable=Set<String>()
    private var sequence=0
    private var leader:String?
    private var started:Double?
    private var lastSuccess:Double?
    private var window:[(Double,UInt64)]=[]
    static func now() -> Double {ProcessInfo.processInfo.systemUptime}
    func reset(){
        lock.lock();defer{lock.unlock()}
        stats=Counters();ranks=[:];visited=[];unavailable=[];leader=nil;sequence=0;window=[];started=nil;lastSuccess=nil
    }
    func configured(_ list:Mainland.List) {
        lock.lock();defer{lock.unlock()}
        stats.candidates=list.selected.count
        stats.offered=list.count;stats.noTLS=list.noTLS;stats.other=list.other;stats.unclassified=list.unclassified
        stats.probes=list.probed;stats.tlsFailures=list.tlsFailures;stats.firstMs=0
        ranks=[:];unavailable=[];leader=nil;sequence=0
        for host in list.selected {ranks[host]=Host(cost:list.initial[host] ?? 1)}
        if let best=list.selected.first,let delay=list.initial[best]{stats.firstMs=Int(1000*delay)}
    }
    func approved(_ url:URL)->Bool {
        guard Mainland.validTransfer(url),let name=url.host else{return false}
        lock.lock();defer{lock.unlock()}
        return ranks["https://"+name] != nil
    }
    private func redirected() {
        lock.lock();defer{lock.unlock()};stats.redirects+=1
    }
    private func contentResult(_ host:String,code:Int32) {
        lock.lock();defer{lock.unlock()}
        if LabNetwork.retryable(code) {unavailable.insert(host)}
        else if (200...299).contains(code) {unavailable.remove(host)}
    }
    private func failedEndpoints() -> Set<String> {
        lock.lock();defer{lock.unlock()};return unavailable
    }

    // Manifest and chunk requests share the same validation. Only transient
    // content failures influence the existing retry, never a sign-in failure.
    func fetch(_ url:URL,timeout:Double,
               send:(URLRequest) async throws -> (Data,URLResponse) = {try await StrictContentTransport.session.data(for:$0)}) async throws -> (Data,URLResponse) {
        #if LAB_LOOPBACK_TEST
        guard url.scheme=="http",url.host=="127.0.0.1" else {throw DirectoryFailure(code:620)}
        #else
        guard approved(url) else {throw DirectoryFailure(code:620)}
        #endif
        let endpoint="https://"+(url.host ?? "")
        do {
            var (data,reply)=try await send(URLRequest(url:url,timeoutInterval:timeout))
            guard reply.url==url else {throw DirectoryFailure(code:620)}
            if let http=reply as? HTTPURLResponse,[301,302,303,307,308].contains(http.statusCode) {
                guard let location=http.value(forHTTPHeaderField:"Location"),
                      let next=Mainland.delivery(location,from:url) else {throw DirectoryFailure(code:622)}
                redirected()
                (data,reply)=try await send(URLRequest(url:next,timeoutInterval:timeout))
                guard reply.url==next else {throw DirectoryFailure(code:622)}
            }
            contentResult(endpoint,code:Int32(clamping:(reply as? HTTPURLResponse)?.statusCode ?? 0))
            return (data,reply)
        }catch {
            contentResult(endpoint,code:LabNetwork.diagnostic(error))
            throw error
        }
    }

    func select(_ rows:[Mainland.Server],
                supplement:@escaping () async -> [Mainland.Server]? = {
                    try? await Mainland.web(StrictContentTransport.session,cell:Mainland.alternateCell)
                },
                using probe:@escaping @Sendable (String) async -> Mainland.Probe = {await Mainland.probe($0)}) async throws -> Mainland.List {
        var result=Mainland.List(rows)
        try await result.test(avoiding:failedEndpoints(),supplement:supplement,using:probe)
        configured(result)
        return result
    }
    func snapshot(track:Bool=true)->(Counters,Double){
        lock.lock();defer{lock.unlock()}
        if !track {return (stats,0)}
        let now=Self.now()
        if window.isEmpty || now-window.last!.0>=0.15 {window.append((now,stats.bytes))}
        while window.count>2 && window[1].0<now-5 {window.removeFirst()}
        let first=window[0]
        return (stats,Double(stats.bytes-first.1)/max(0.4,now-first.0))
    }
    func choose(_ ordered:[String],avoiding:Set<String>,now:Double=LabRoutes.now())->String {
        lock.lock();defer{lock.unlock()}
        if started==nil {started=now;window=[(now,stats.bytes)]}
        sequence &+= 1
        let fresh=ordered.filter{!avoiding.contains($0)}
        let pool=fresh.isEmpty ? ordered : fresh
        let active=pool.filter{(ranks[$0]?.until ?? 0)<=now}
        let best:String
        if active.isEmpty {
            best=pool.min{(ranks[$0]?.until ?? 0)<(ranks[$1]?.until ?? 0)}!
        }else if let untested=active.filter({ (ranks[$0]?.samples ?? 0)==0 && (ranks[$0]?.busy ?? 0)==0 }).min(by: { (ranks[$0]?.cost ?? 1)<(ranks[$1]?.cost ?? 1) }) {
            best=untested
        }else if active.count>1 && sequence%48==0 {
            best=active.filter{$0 != leader}.min{(ranks[$0]?.samples ?? 0)<(ranks[$1]?.samples ?? 0)} ?? active[0]
        }else{
            func cost(_ host:String)->Double{
                let state=ranks[host] ?? Host(cost:0.5)
                return state.cost * (1+Double(state.busy)*0.18)
            }
            best=active.min{cost($0)<cost($1)}!
        }
        ranks[best]?.busy+=1
        return best
    }
    func release(_ host:String){
        lock.lock();defer{lock.unlock()}
        if let n=ranks[host]?.busy {ranks[host]?.busy=max(0,n-1)}
    }
    func success(_ host:String,bytes:Int,elapsed:Double,switched:Bool=false,now:Double=LabRoutes.now()){
        lock.lock();defer{lock.unlock()}
        guard var rank=ranks[host] else {return}
        // Model the per-request overhead as well as bytes. A small compressed
        // chunk should not automatically win over a large, fast transfer.
        let sample=max(0.001,elapsed)/(1+Double(bytes)/131072)
        rank.cost=rank.samples==0 ? sample : 0.75*rank.cost+0.25*sample
        rank.strikes=0;rank.samples+=1;rank.until=0;ranks[host]=rank
        stats.completed+=1;stats.bytes+=UInt64(bytes)
        visited.insert(host);stats.used=visited.count
        if switched {stats.recoveries+=1}
        if let old=leader,old != host,let current=ranks[old] {
            if current.until>now || rank.cost<current.cost*0.82 {
                leader=host;stats.changes+=1
            }
        }else {leader=host}
        if let base=lastSuccess ?? started {stats.longestMs=max(stats.longestMs,Int(1000*max(0,now-base)))}
        if let base=started {stats.elapsedMs=Int(1000*max(0,now-base))}
        lastSuccess=now
    }
    func failure(_ host:String, timeout:Bool, code:Int=0, now:Double=LabRoutes.now()) {
        lock.lock();defer{lock.unlock()}
        guard var rank=ranks[host] else {return}
        rank.strikes=min(5,rank.strikes+1)
        rank.until=now+Double(rank.strikes)*(timeout ? 12:5);rank.samples=0
        ranks[host]=rank;stats.failed+=1;stats.lastError=code
        if timeout {stats.timeouts+=1}
    }
}

#if !LAB_ROUTE_TEST
extension LabRoutes {
    static func probe() async throws -> Mainland.List {
        guard let rows=await Mainland.directories() else{throw DirectoryFailure(code:621)}
        return try await shared.select(rows)
    }
    @MainActor private static func directory(_ steam:SteamCMSession,cell:UInt32) async -> [Mainland.Server]? {
        async let web = cell==Mainland.alternateCell
            ? try? await Mainland.web(StrictContentTransport.session,cell:cell)
            : await Mainland.directories()
        var sessionEntries:[Mainland.Server]?
        if let reply=try? await steam.callServiceMethodWithResult(method:.mainlandDirectory,body:Mainland.request(cell),timeout:8),
           reply.eresult==1 {sessionEntries=try? Mainland.fromSession(reply.body)}
        let publicEntries=await web
        guard sessionEntries != nil || publicEntries != nil else {return nil}
        return (sessionEntries ?? [])+(publicEntries ?? [])
    }
    @MainActor static func discover(_ steam:SteamCMSession,_ app:UInt32) async throws -> [String] {
        guard app==413150 else {throw DirectoryFailure(code:620)}
        let rows=await directory(steam,cell:Mainland.cells[0])
        try Task.checkCancellation()
        guard let rows else {throw DirectoryFailure(code:621)}
        let result=try await shared.select(rows,supplement:{
            await directory(steam,cell:Mainland.alternateCell)
        })
        guard !result.selected.isEmpty else{throw DirectoryFailure(code:620)}
        return result.selected
    }
}
#endif
