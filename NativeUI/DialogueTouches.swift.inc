private extension StardewPanelPresentation {
    var acceptsDialogueTap: Bool {
        number("dialogue.canAdvance") != 0 && number("dialogue.count") == 0 &&
            number("dialogue.expectsChoices") == 0 && !text("dialogue.text").isEmpty
    }
}

/// Observes the companion surface without covering its buttons or scroll view.
@MainActor private final class SVDialogueTouches: NSObject, UIGestureRecognizerDelegate {
    private weak var model: StardewDuoModel?
    private weak var canvas: UIView?
    private weak var outer: UIView?
    private let controls = NSHashTable<UIView>.weakObjects()
    private var captured: StardewPanelPresentation?
    private var began: TimeInterval = 0

    func install(model: StardewDuoModel, canvas: UIView, outer: UIView?) {
        self.model = model
        self.canvas = canvas
        self.outer = outer
        let tap = UITapGestureRecognizer(target: self, action: #selector(released))
        tap.delegate = self
        tap.cancelsTouchesInView = false
        tap.delaysTouchesBegan = false
        tap.delaysTouchesEnded = false
        (outer ?? canvas).addGestureRecognizer(tap)
    }

    func exclude(_ control: UIView) { controls.add(control) }

    func gestureRecognizer(_ gesture: UIGestureRecognizer, shouldReceive touch: UITouch) -> Bool {
        captured = nil
        guard let model, let canvas, let hit = touch.view, model.dialogueActive,
              model.panelInputReady, model.dialogue.acceptsDialogueTap,
              hit.isDescendant(of: canvas) || hit === outer || hit === model.remoteBoard else { return false }
        for view in controls.allObjects where view.window === hit.window {
            if view.bounds.contains(touch.location(in: view)) { return false }
        }
        var ancestor: UIView? = hit
        while let view = ancestor {
            if view is UIControl { return false }
            if let scroll = view as? UIScrollView, scroll.isDecelerating || scroll.isDragging { return false }
            if view === gesture.view { break }
            ancestor = view.superview
        }
        captured = model.dialogue
        began = ProcessInfo.processInfo.systemUptime
        return true
    }

    func gestureRecognizer(_ gesture: UIGestureRecognizer,
                           shouldRecognizeSimultaneouslyWith other: UIGestureRecognizer) -> Bool { true }

    @objc private func released(_ gesture: UITapGestureRecognizer) {
        defer { captured = nil }
        guard gesture.state == .ended, ProcessInfo.processInfo.systemUptime - began < 0.55,
              let page = captured, let model,
              page.revision == model.dialogue.revision, model.panelInputReady, model.dialogue.acceptsDialogueTap
        else { return }
        model.dialogueTap("ui", presentation: page)
    }
}

/// SwiftUI buttons may share a native hit-test view. Track their actual laid-out rectangles.
private struct SVDialogueControlArea: UIViewRepresentable {
    let model: StardewDuoModel
    func makeUIView(context: Context) -> UIView {
        let view = UIView()
        view.isUserInteractionEnabled = false
        view.accessibilityElementsHidden = true
        model.dialogueTouches.exclude(view)
        return view
    }
    func updateUIView(_ view: UIView, context: Context) {}
}
