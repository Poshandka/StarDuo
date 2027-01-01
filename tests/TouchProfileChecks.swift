// Compile next to the reconstructed TouchControls.swift with the macOS SDK.
import Foundation

@main
struct TouchProfileChecks {
    static func main() throws {
        let suite = "StarDuoTests." + UUID().uuidString
        let store = UserDefaults(suiteName: suite)!
        defer { store.removePersistentDomain(forName: suite) }
        let old = #"{"scale":1.1,"opacity":0.7,"deadZone":0.11,"offsets":{"rightStick":{"x":0.1,"y":0.2}},"slowWalkRadius":0.6}"#
        store.set(Data(old.utf8), forKey: "DmTouchLandscapeV1")
        let initial = TouchControlProfile.load(false, defaults: store)
        precondition(initial.scale == 1.1 && initial.opacity == 0.7 && initial.slowWalkRadius == 0.6)
        precondition(initial.offsets["rightStick"]?.x == 0.1 && initial.hiddenControls == nil)
        let ids = ["leftStick","rightStick","LS","RS","A","B","X","Y","up","down","left","right","LT","LB","RT","RB","View","Menu","layout"]
        var draft = initial
        for id in ids {
            draft.setVisible(false, id: id)
            precondition(TouchControlProfile.load(false, defaults: store) == initial)
            precondition(draft.dictionary["hiddenControls"] as? [String] == [id])
            draft.setVisible(true, id: id)
            precondition(draft == initial)
        }
        for id in ids { draft.setVisible(false, id: id) }
        draft.save(false, defaults: store)
        precondition(TouchControlProfile.load(false, defaults: store) == draft)
        var other = TouchControlProfile.load(true, defaults: store)
        precondition(other == TouchControlProfile())
        other.setVisible(false, id: "LS")
        other.save(true, defaults: store)
        precondition(TouchControlProfile.load(false, defaults: store).hiddenControls == Set(ids))
        draft.hiddenControls = nil
        draft.save(false, defaults: store)
        precondition(TouchControlProfile.load(false, defaults: store) == initial)
        precondition(TouchControlProfile.load(true, defaults: store).hiddenControls == ["LS"])
        print("Passed legacy profile, \(ids.count) independent switches, save, restore and orientation checks")
    }
}
