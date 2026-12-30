import SwiftUI
import UIKit

@MainActor private final class CloudPanelModel: ObservableObject {
    weak var host: UIViewController?
    var closeLauncherSheet: (() -> Void)?
    private func finish() {
        if let closeLauncherSheet { closeLauncherSheet() }
        else { host?.dismiss(animated: true) }
    }
    @Published var message = "先关闭电脑上的游戏，等 Steam 完成同步。"
    @Published var qr: UIImage?
    @Published var link: URL?
    @Published var rows: [FarmSlot] = []
    @Published var comparison: CloudComparison?
    @Published var connected = false
    @Published var accountName = ""
    @Published var busy = false
    @Published var cancellable = false
    private var challenge: SteamQRAuth?
    private var sheet: AccountSheet?
    private var job: Task<Void, Never>?
    private var sync: FarmSync?
    private var service: CloudService?
    private var local = Set<FarmSlot>()
    private var snapshot: CloudCatalog?

    func location(_ slot: FarmSlot) -> String {
        let here = local.contains(slot)
        if let snapshot, snapshot.slots.contains(slot) {
            guard (try? snapshot.target(slot)) != nil else { return "云端缺件或目录冲突" }
            return here ? "本机和 Steam" : "仅 Steam"
        }
        return "仅本机"
    }

    private func run(_ status: String, canCancel: Bool = true, action: @escaping @MainActor () async throws -> Void) {
        guard !busy else { return }
        busy = true
        message = status
        cancellable = canCancel
        job = Task {
            defer {
                self.qr = nil
                self.link = nil
                self.challenge?.cancel()
                self.challenge = nil
                self.sheet = nil
                self.busy = false
                self.job = nil
            }
            do { try await action() }
            catch {
                if !self.connected {
                    await self.service?.close()
                    self.service = nil
                    self.sync = nil
                }
                self.comparison = nil
                if Task.isCancelled { self.message = "已取消" }
                else if let problem = error as? CloudFailure { self.message = problem.rawValue }
                else if (error as NSError).domain == NSCocoaErrorDomain { self.message = CloudFailure.write.rawValue }
                else {
                    switch LabNetwork.diagnostic(error) {
                    case 603: self.message = "二维码已过期，请重新登录。"
                    case 610, 611, 612: self.message = CloudFailure.account.rawValue
                    default: self.message = "连接未完成，请检查网络后重试。"
                    }
                }
            }
        }
    }

    func cancel() {
        guard busy && cancellable else { return }
        job?.cancel()
        challenge?.cancel()
        sheet?.cancel()
        qr = nil
        link = nil
    }

    func login(password: Bool) {
        #if targetEnvironment(simulator)
        message = "模拟器不连接 Steam，请在设备上使用。"
        #else
        guard let host, !connected else { return }
        run("正在连接 Steam…") { [self] in
            SteamHost.prepareConnection()
            let auth: LabAuth
            if password {
                let entry = AccountSheet(host)
                sheet = entry
                auth = try await entry.login()
            } else {
                let sign = SteamQRAuth()
                challenge = sign
                sign.onNewChallenge = { [weak self] next, value in
                    guard let self, let url = EntitlementGate.allowedLink(value) else { self?.cancel(); return }
                    self.qr = next
                    self.link = url
                }
                let first = try await sign.beginQRAuth()
                guard case .showingQR(_, let value) = sign.authState,
                      let url = EntitlementGate.allowedLink(value) else { throw CloudFailure.account }
                qr = first
                link = url
                message = "请用 Steam 扫码并批准登录，勿分享二维码。"
                auth = try await sign.pollForConfirmation()
                qr = nil
                link = nil
                sign.cancel()
            }
            while UIApplication.shared.applicationState != .active {
                try await Task.sleep(nanoseconds: 200_000_000)
            }
            try Task.checkCancellation()
            let api = CloudService()
            service = api
            message = "正在核对游戏授权与存档范围…"
            try await api.login(auth)
            let files = FileManager.default
            let store = CloudStore(documents: try files.url(for: .documentDirectory, in: .userDomainMask,
                                                             appropriateFor: nil, create: true),
                                   support: try files.url(for: .applicationSupportDirectory, in: .userDomainMask,
                                                          appropriateFor: nil, create: true))
            let flow = FarmSync(store: store, server: api)
            sync = flow
            try await list(flow)
            accountName = auth.accountName
            connected = true
        }
        #endif
    }

    private func list(_ flow: FarmSync) async throws {
        comparison = nil
        let remote = try await flow.server.catalog()
        try Task.checkCancellation()
        local = try flow.store.slots()
        snapshot = remote
        rows = local.union(remote.slots).sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
        message = rows.isEmpty ? "还没有完整的过夜存档。" : "选择一个农场比较进度。确认前不会替换任何存档。"
    }

    func refresh() {
        guard let sync else { return }
        run("正在获取存档清单…") { try await self.list(sync) }
    }

    func compare(_ slot: FarmSlot) {
        guard let sync else { return }
        run("正在核对两份文件…") { [self] in
            let result = try await sync.compare(slot)
            try Task.checkCancellation()
            comparison = result
            switch result.plan {
            case .same: message = "本机和 Steam 的过夜进度一致。"
            case .conflict: message = "两份进度不同，已分别备份。请选择要保留的版本，或返回稍后处理。"
            case .receive: message = result.local == nil ? "可将 Steam 存档下载到本机。" : "Steam 进度有更新。"
            case .send: message = result.cloud == nil ? "可在 Steam 上新建这个农场。" : "本机有尚未上传的进度。"
            }
            if result.record.attempted != nil { message = "上次上传结果未确认，请重新核对这两份进度。" }
        }
    }

    func apply(_ direction: CloudPlan) {
        guard let sync, let match = comparison else { return }
        run(direction == .send ? "正在备份、上传并回读核对…" : "正在备份并接收存档…", canCancel: false) { [self] in
            try await sync.apply(direction, to: match)
            let verified = try await sync.compare(match.slot)
            try cloudCheck(verified.plan == .same, .changed)
            comparison = verified
            message = "同步完成，两端文件已核对。若另有 iCloud 进度，请勿用旧快照覆盖本机。"
        }
    }

    func play() {
        guard let sync, let service, let match = comparison, match.plan == .same && match.writable else { return }
        run("正在确认本次游玩的农场…") { [self] in
            let ready = try await sync.compare(match.slot)
            try Task.checkCancellation()
            guard ready.plan == .same, ready.writable, let farm = ready.local,
                  farm.digest == match.local?.digest else { throw CloudFailure.changed }
            CloudPlay.start(service, sync, farm)
            finish()
        }
    }

    func leave() {
        run("正在退出…", canCancel: false) { [self] in
            await service?.close()
            finish()
        }
    }
}

private struct CloudPanel: View {
    @ObservedObject var model: CloudPanelModel
    @State private var approval: CloudPlan?
    private let ink = Color(red: 0.31, green: 0.15, blue: 0.07)
    private let pine = Color(red: 0.10, green: 0.36, blue: 0.23)

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Button(model.connected ? "退出登录" : "返回", action: model.leave).disabled(model.busy)
                Spacer()
                if model.connected {
                    Button("刷新清单", action: model.refresh).disabled(model.busy)
                }
            }.font(.headline).padding()
            ScrollView {
                VStack(spacing: 18) {
                    Label("Steam 云存档", systemImage: "icloud.fill")
                        .font(.largeTitle.bold()).accessibilityAddTraits(.isHeader)
                    if let qr = model.qr {
                        Image(uiImage: qr).interpolation(.none).resizable().scaledToFit()
                            .frame(maxWidth: 240).padding().background(.white).accessibilityLabel("Steam 登录二维码")
                    }
                    if model.connected {
                        Text("Steam 账号 · \(model.accountName)").font(.subheadline).privacySensitive()
                    }
                    Text(model.message).font(.headline).multilineTextAlignment(.center)
                    if model.busy {
                        ProgressView()
                        if let url = model.link {
                            Button("打开 Steam 确认") {
                                UIApplication.shared.open(url, options: [.universalLinksOnly: true])
                            }
                        }
                        if model.cancellable { Button("取消", action: model.cancel) }
                    } else if let match = model.comparison {
                        detail(match)
                    } else if model.connected {
                        ForEach(model.rows, id: \.self) { slot in
                            Button { model.compare(slot) } label: {
                                HStack {
                                    VStack(alignment: .leading, spacing: 6) {
                                        Text(verbatim: slot.name).font(.headline)
                                        Text(model.location(slot)).font(.subheadline)
                                    }
                                    Spacer()
                                    Image(systemName: "chevron.right")
                                }.padding().frame(maxWidth: .infinity).background(.white.opacity(0.64), in: .rect(cornerRadius: 12))
                            }.buttonStyle(.plain)
                        }
                    } else {
                        Text("第三方客户端直连 Steam，登录仅本次有效。只同步选中农场的主存档和 SaveGameInfo。日间续玩和备份留在本机。模组请到启动设置里的「Mod 与配置同步」单独操作。")
                        Button("扫码登录") { model.login(password: false) }
                        Button("账号登录") { model.login(password: true) }
                    }
                    if model.connected && !model.busy {
                        Text("更换设备前请完成过夜保存，关闭另一端游戏。备份位于「文件 → Stardew → Steam云存档备份」。")
                            .font(.footnote)
                    }
                }.frame(maxWidth: 540).padding(22).frame(maxWidth: .infinity)
            }.buttonStyle(.borderedProminent).controlSize(.large)
        }
        .foregroundStyle(ink).tint(pine)
        .background(LinearGradient(colors: [Color(red: 1, green: 0.92, blue: 0.70), Color(red: 1, green: 0.84, blue: 0.54)],
                                   startPoint: .top, endPoint: .bottom).ignoresSafeArea())
        .preferredColorScheme(.light)
    }

    @ViewBuilder private func detail(_ match: CloudComparison) -> some View {
        Text(verbatim: match.slot.name).font(.title3.bold())
        VStack(alignment: .leading, spacing: 12) {
            Text("本机　\(match.local?.progress.summary ?? "无存档")")
            Text("云端　\(match.cloud?.progress.summary ?? "无存档")")
        }.frame(maxWidth: .infinity, alignment: .leading).padding().background(.white.opacity(0.62), in: .rect(cornerRadius: 12))
        if match.plan == .receive || match.plan == .conflict {
            Button(match.local == nil ? "下载到本机" : "用云端进度替换本机") { approval = .receive }
        }
        if match.plan == .send || match.plan == .conflict {
            if match.writable {
                Button(match.cloud == nil ? "上传到 Steam" : "用本机进度替换云端") { approval = .send }
            } else { Text("此 Steam 存档目录只支持读取。") }
        }
        if match.plan == .same && match.writable {
            Button("本次过夜自动上传并开始游戏") { approval = .same }
            Text("请在标题页加载这个农场。退出应用后需重新授权，离线进度可在下次登录后比较并补传。").font(.footnote)
        }
        Button("返回农场列表", action: model.refresh).buttonStyle(.bordered)
            .alert(approval == .same ? "为该农场开启本次过夜上传？" :
                   (approval == .send ? "确认使用本机进度？" : "确认使用云端进度？"),
                   isPresented: Binding(get: { approval != nil }, set: { if !$0 { approval = nil } }), presenting: approval) { action in
                Button("取消", role: .cancel) {}
                Button("确认") {
                    if action == .same { model.play() } else { model.apply(action) }
                }
            } message: { action in
                Text(action == .same ? "仅在本次游玩时上传这个农场的新一天。本次跳过 iCloud 存档同步。请勿同时在电脑上游玩。两端都改动时会暂停。"
                     : "\(match.slot.name)\n\(action == .send ? "本机 → Steam" : "Steam → 本机")\n已有进度会先在本机备份。")
            }
    }
}

@_cdecl("sd_cloud_panel")
@MainActor public func presentCloudPanel(_ ptr: UnsafeMutableRawPointer) {
    let parent = Unmanaged<UIViewController>.fromOpaque(ptr).takeUnretainedValue()
    parent.present(cloudController(), animated: true)
}

@MainActor private func cloudController() -> UIHostingController<CloudPanel> {
    let model = CloudPanelModel()
    let host = UIHostingController(rootView: CloudPanel(model: model))
    host.modalPresentationStyle = .fullScreen
    model.host = host
    return host
}

// The shared launcher presents a SwiftUI cover. Its owner dismisses the cover and
// requests a normal title launch only when the user explicitly armed CloudPlay.
@_cdecl("sd_cloud_controller")
@MainActor public func embeddedCloudController() -> UnsafeMutableRawPointer {
    let host = cloudController()
    host.rootView.model.closeLauncherSheet = {
        NotificationCenter.default.post(name: .init("StarDuoCloudClosed"), object: nil)
    }
    return Unmanaged.passRetained(host).toOpaque()
}
