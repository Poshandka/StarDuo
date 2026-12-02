struct PcRemoteMenuActions {
    let disconnect: () -> Void
    let leave: () -> Void
}

@MainActor func pcRemoteMapFocus() -> CGPoint? { activeStardewModel?.mapFocus }

private struct PcRemoteConnectionMenu: View {
    let model: StardewDuoModel
    let actions: PcRemoteMenuActions
    @State private var showControllerMapping = false

    var body: some View {
        let host = DMCompanionRemote.shared().status["host"] as? String ?? ""
        Menu {
            Section {
                Button("手柄按键映射") { showControllerMapping = true }
                Button(companionText("Disconnect"), action: actions.disconnect)
                Button(companionText("Return to game setup"), action: actions.leave)
            } header: { Text(verbatim: host) }
        } label: {
            ZStack(alignment: .bottomTrailing) {
                Image(systemName: "link").font(.system(size: 17, weight: .bold))
                    .frame(width: 32, height: 30)
                    .background(SVBox(model: model, edge: 5, fill: svCream))
                Rectangle().fill(Color(red: 0.31, green: 0.54, blue: 0.20))
                    .frame(width: 7, height: 7).border(svWood, width: 1)
                    .padding(3)
            }.foregroundStyle(svInk).frame(width: 44, height: 44).contentShape(Rectangle())
        }
        .accessibilityLabel(companionText("Connected"))
        .accessibilityValue(host)
        .accessibilityIdentifier("second-screen.connection")
        .sheet(isPresented: $showControllerMapping) { ControllerMappingEditor() }
    }
}

private extension View {
    @ViewBuilder func pcRemoteReadingPosition<ID: Hashable>(_ row: Binding<ID?>) -> some View {
        if dm_gamepad_remote_phone_enabled() != 0 {
            scrollPosition(id: row, anchor: .top)
        } else {
            self
        }
    }
}
