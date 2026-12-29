import Foundation
@main struct GateTest {
    static func main() {
        var accepted=0
        var cases=0
        for owned in [true,false] { for id: UInt32 in [413150,0] { for build: UInt32 in [16826371,16826372] {
            for branch in ["public","beta"] { for dir in ["Stardew Valley","../Stardew Valley"] { for windows in [true,false] {
                let ok=EntitlementGate.allows(owned:owned,id:id,buildID:build,branch:branch,folder:dir,hasWindows:windows)
                if ok { precondition(cases==0); accepted+=1 }
                cases+=1
            } } }
        } } }
        precondition(accepted==1 && cases==64)
        for path in ["http://s.team/q/1/a","https://s.team.chat/q/1/a","https://someone@s.team/q/1/a","https://s.team/store/1/a","https://s.team:5432/q/1/a"] {
            precondition(EntitlementGate.allowedLink(path)==nil)
        }
        precondition(EntitlementGate.allowedLink("https://s.team/q/1/fixture") != nil)
        print("64 combinations (1 accepted), 6 universal-link checks")
    }
}
