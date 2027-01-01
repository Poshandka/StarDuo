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
        let compact: Set<String> = ["rightStick", "LS", "RS", "up", "down", "left", "right"]
        precondition(initial.effectiveHiddenControls == compact)
        precondition(TouchControlProfile().effectiveHiddenControls == compact)
        precondition(initial.scale == 1.1 && initial.opacity == 0.7 && initial.slowWalkRadius == 0.6)
        precondition(initial.offsets["rightStick"]?.x == 0.1 && initial.hiddenControls == nil)
        let ids = ["leftStick","rightStick","LS","RS","A","B","X","Y","up","down","left","right","LT","LB","RT","RB","View","Menu","layout"]
        var draft = initial
        for id in ids {
            draft.setVisible(compact.contains(id), id: id)
            precondition(TouchControlProfile.load(false, defaults: store) == initial)
            precondition(Set(draft.dictionary["hiddenControls"] as! [String]) == compact.symmetricDifference([id]))
            draft.setVisible(!compact.contains(id), id: id)
            precondition(draft == initial)
        }
        for id in ids { draft.setVisible(true, id: id) }
        precondition(draft.dictionary["hiddenControls"] as? [String] == [])
        draft.save(false, defaults: store)
        precondition(TouchControlProfile.load(false, defaults: store).effectiveHiddenControls.isEmpty)
        for id in ids { draft.setVisible(false, id: id) }
        draft.save(false, defaults: store)
        precondition(TouchControlProfile.load(false, defaults: store) == draft)
        var other = TouchControlProfile.load(true, defaults: store)
        precondition(other == TouchControlProfile())
        other.setVisible(true, id: "rightStick")
        other.save(true, defaults: store)
        precondition(TouchControlProfile.load(false, defaults: store).hiddenControls == Set(ids))
        draft.hiddenControls = nil
        draft.save(false, defaults: store)
        precondition(TouchControlProfile.load(false, defaults: store) == initial)
        precondition(TouchControlProfile.load(true, defaults: store).hiddenControls == compact.subtracting(["rightStick"]))
        print("Passed legacy profile, \(ids.count) independent switches, save, restore and orientation checks")
    }
}
