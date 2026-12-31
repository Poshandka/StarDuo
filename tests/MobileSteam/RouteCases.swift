import Foundation
@main struct RouteCases {
    static func main() async throws {
        let a="cache7-sha1.steamcontent.com",b="cache2-pek2.steamcontent.com",partner="st.dl.eccdnx.com"
        let first="https://"+a,second="https://"+b,third="https://"+partner
        precondition(Mainland.request(47)==Data([8,47,16,80]))
        let sample:[String:Any]=["host":a.uppercased(),"https_support":"mandatory","cell_id":"47"]
        let rows:[String:Any]=["response":["servers":[sample,sample,["host":b,"cell_id":46,"https_support":"optional"],["host":partner,"cell_id":0,"https_support":"unavailable"],["host":a,"use_as_proxy":true,"https_support":"mandatory"]]]]
        let web=try Mainland.json(JSONSerialization.data(withJSONObject:rows))
        var list=Mainland.List(web)
        precondition(list.selected.isEmpty && list.candidates==[first,second,third])
        try await list.test(using:{ $0==first ? .tls : .ok($0==third ? 0.02:0.13) })
        precondition(list.selected==[third,second] && list.tlsFailures==1)
        try await list.test(using:{_ in .unreachable})
        precondition(list.selected.isEmpty && list.unreachable==3)
        try await list.test(using:{ $0==third ? .unreachable : .ok($0==second ? 0.04:0.08) })
        precondition(list.selected==[second,first])
        func row(_ host:String)->Mainland.Server { var a=Mainland.Server();a.host=host;a.https="optional";a.location=47;return a }
        precondition(Mainland.List([]).candidates.isEmpty)
        for host in ["cache1-hkg1.steamcontent.com","cache1-tyo3.steamcontent.com","cache1-sgp1.steamcontent.com","cdn.steamcontent.com",a+".evil",a+"@evil",a+":443",a+"/..","cache7-sha.steamcontent.com","cache0-sha1.cn","st.dl.eccdnx.com.example.org"] {
            precondition(row(host).candidate==nil)
        }
        var blocked=row(a);blocked.location=33;precondition(blocked.candidate==nil)
        blocked=row(a);blocked.allowed=[2000];precondition(blocked.candidate==nil)
        blocked=row(a);blocked.https="none";precondition(blocked.candidate==nil)
        blocked=row(a);blocked.vhost="cache1-hkg1.steamcontent.com";precondition(blocked.candidate==nil)
        blocked=row(partner);blocked.domesticClientOnly=true;precondition(blocked.candidate==nil)
        var pb=ProtobufEncoder(),outer=ProtobufEncoder()
        pb.writeString(fieldNumber:8,value:b);pb.writeUInt32(fieldNumber:3,value:46)
        pb.writeString(fieldNumber:12,value:"mandatory");pb.writeUInt32(fieldNumber:13,value:413150)
        outer.writeSubmessage(fieldNumber:1,value:pb.data)
        let cm=try Mainland.fromSession(outer.data)
        precondition(Mainland.List(cm).candidates==[second])
        let path="/depot/413151/chunk/"+String(repeating:"b",count:40)
        let src=URL(string:third+path+"?auth=dummy")!
        precondition(Mainland.validTransfer(src))
        precondition(!Mainland.validTransfer(URL(string:first+"/other/413151/chunk/hash")!))
        precondition(!Mainland.validTransfer(URL(string:"http://"+b+path)!))
        precondition(Mainland.validTransfer(URL(string:first+"/depot/413151/manifest/12345/5/112233?auth=dummy")!))
        let edge="gstore.val.smogfly.com"
        precondition(Mainland.delivery("http://"+edge+path,from:src)?.absoluteString=="https://"+edge+path)
        for host in ["example.org","localhost","192.168.1.1",edge+"@unknown.test","fake."+edge,edge+":1234"] {
            precondition(Mainland.delivery("https://"+host+path,from:src)==nil)
        }
        precondition(Mainland.delivery("https://"+edge+path+"?auth=dummy",from:src)==nil)
        let r=LabRoutes();r.reset();r.configured(list)
        precondition(!r.approved(src) && r.approved(URL(string:first+path)!))
        let ordered=[first,second]
        let preferred=r.choose(ordered,avoiding:[],now:1)
        precondition(preferred==second)
        r.failure(second,timeout:true,now:1.1);r.release(second)
        let other=r.choose(ordered,avoiding:[second],now:1.2)
        precondition(other==first)
        r.success(other,bytes:10000,elapsed:1.2,switched:true,now:2.4);r.release(other)
        precondition(r.choose(ordered,avoiding:[],now:3)==first);r.release(first)
        precondition(r.choose(ordered,avoiding:[],now:14)==second)
        r.success(second,bytes:10000,elapsed:0.07,now:14.1);r.release(second)
        var count=0
        for i in 0..<100 {
            let h=r.choose(ordered,avoiding:[],now:15+Double(i))
            if h==second{count+=1}
            r.success(h,bytes:10000,elapsed:h==second ? 0.07:1.2,now:16+Double(i));r.release(h)
        }
        let stats=r.snapshot().0
        precondition(count>=95 && stats.completed==102 && stats.failed==1 && stats.used==2 && stats.recoveries==1)
        r.reset();precondition(!r.approved(URL(string:first+path)!))
        print("PASS filtered web+CM, TLS gates, redirects, timeout, failover, cooldown, 100 transfers with \(count) on faster route")
        if CommandLine.arguments.contains("--live"){
            guard let found=await Mainland.directories() else {throw DirectoryFailure(code:621)}
            let live=try await LabRoutes().select(found)
            print("Live directory: rows \(live.count) preferred \(live.candidates.count) other candidates \(live.alternates.count) tested \(live.probed) ready \(live.selected.count)")
            // Public HEAD connectivity checks, not authorization to use these hosts.
            var publicTest=Mainland.List(Mainland.partnerHosts.map{row($0)})
            try await publicTest.test()
            print("Public TLS isolation: tested \(publicTest.probed) validated \(publicTest.selected.count) rejected \(publicTest.tlsFailures)")
        }
    }
}
