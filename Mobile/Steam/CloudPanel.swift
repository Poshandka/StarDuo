import SwiftUI
import UIKit

@MainActor private final class CloudPanelModel: ObservableObject {
    weak var host: UIViewController?
    var closeLauncherSheet: (() -> Void)?
    private func finish() {
        if let closeLauncherSheet { closeLauncherSheet() }
        else { host?.dismiss(animated: true) }
    }
    @Published var message = "请先退出电脑上的游戏\n等 Steam 同步完成后再登录"
    @Published var warning = false
    @Published var qr: UIImage?
    @Published var link: URL?
    @Published var rows: [FarmSlot] = []
    @Published var comparison: CloudComparison?
    @Published var repair: CloudRepair?
    @Published var connected = false
    @Published var accountName = ""
    @Published var busy = false
    @Published var cancellable = false
    private var challenge: SteamQRAuth?
    private var sheet: AccountSheet?
    private var job: Task<Void, Never>?
    private var leaveAfterCancellation = false

    // Before sign-in is complete Back may cancel the login. Once signed in,
    // leaving while a comparison, upload or repair is running stays disabled.
    var canLeave: Bool { !busy || (!connected && cancellable) }
    private var sync: FarmSync?
    private var service: CloudService?
    private var local = Set<FarmSlot>()
    private var snapshot: CloudCatalog?

    func location(_ slot: FarmSlot) -> String {
        let here = local.contains(slot)
        if let snapshot, snapshot.slots.contains(slot) {
            if let issue = snapshot.issue(for: slot) { return issue }
            return here ? "本机和 Steam" : "仅 Steam"
        }
        return "仅本机"
    }

    private func run(_ status: String, canCancel: Bool = true, action: @escaping @MainActor () async throws -> Void) {
        guard !busy else { return }
        busy = true
        warning = false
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
                if self.leaveAfterCancellation {
                    self.leaveAfterCancellation = false
                    self.finish()
                }
            }
            do {
                try Task.checkCancellation()
                try await action()
            }
            catch {
                if !self.connected {
                    await self.service?.close()
                    self.service = nil
                    self.sync = nil
                }
                self.comparison = nil
                self.repair = nil
                self.warning = !Task.isCancelled
                if Task.isCancelled { self.message = "已取消" }
                else if let problem = error as? CloudFailure { self.message = problem.rawValue }
                else if (error as NSError).domain == NSCocoaErrorDomain { self.message = CloudFailure.write.rawValue }
                else {
                    switch LabNetwork.diagnostic(error) {
                    case -1001: self.message = "Steam 请求超时，请稍后重试。"
                    case -1009: self.message = "网络已断开，请恢复连接后重试。"
                    case -1206 ... -1200: self.message = "无法与 Steam 建立安全连接，请检查设备时间和网络。"
                    case 429: self.message = "Steam 请求过于频繁，请稍后再试。"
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
        warning = true
        message = "模拟器不连接 Steam，请在设备上使用。"
        #else
        guard let host, !connected else { return }
        run("正在连接 Steam…") { [self] in
            SteamHost.prepareConnection()
            var servers = [String]()
            let auth: LabAuth
            if password {
                let entry = AccountSheet(host)
                sheet = entry
                auth = try await entry.login()
            } else {
                let sign = ClientQR()
                challenge = sign
                sign.onNewChallenge = { [weak self] next, value in
                    guard let self, let url = EntitlementGate.allowedLink(value) else { self?.cancel(); return }
                    self.qr = next
                    self.link = url
                }
                let first = try await CloudRetry.run(notice: { attempt in
                    message = attempt == 1 ? "正在尝试另一台 Steam 登录服务器…" : "正在通过 Steam 网页接口重新取码…"
                }) { try await sign.beginQRAuth() }
                guard case .showingQR(_, let value) = sign.authState,
                      let url = EntitlementGate.allowedLink(value) else { throw CloudFailure.account }
                qr = first
                link = url
                message = "请用 Steam 扫码并批准登录，勿分享二维码。"
                auth = try await sign.pollForConfirmation()
                qr = nil
                link = nil
                servers = sign.connectedServers
                sign.cancel()
            }
            while UIApplication.shared.applicationState != .active {
                try await Task.sleep(nanoseconds: 200_000_000)
            }
            try Task.checkCancellation()
            let api = CloudService()
            service = api
            api.onRetry = { [weak self] attempt in
                self?.message = "正在重连 Steam，优先尝试备用服务器（\(attempt)/\(CloudRetry.limit)）…"
            }
            message = "正在核对游戏授权与存档范围…"
            try await PublicDirectory.$preferred.withValue(servers) { try await api.login(auth) }
            try Task.checkCancellation()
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
        repair = nil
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
            if let snapshot, snapshot.repairSource(slot) != nil {
                message = "正在读取主存档并生成 SaveGameInfo…"
                let preview = try await sync.previewRepair(slot, from: snapshot)
                try Task.checkCancellation()
                repair = preview
                message = "已根据主存档生成 SaveGameInfo。请核对农场进度，确认前不会写入。"
                return
            }
            let result = try await sync.compare(slot)
            try Task.checkCancellation()
            comparison = result
            warning = result.plan == .conflict || result.record.attempted != nil
            switch result.plan {
            case .same: message = "本机和 Steam 的过夜进度一致。"
            case .conflict: message = "两份进度不同，已分别备份。请选择要保留的版本，或返回稍后处理。"
            case .receive: message = result.local == nil ? "可将 Steam 存档下载到本机。" : "Steam 进度有更新。"
            case .send: message = result.cloud == nil ? "可在 Steam 上新建这个农场。" : "本机有尚未上传的进度。"
            }
            if result.record.attempted != nil { message = "上次上传结果未确认，请重新核对这两份进度。" }
        }
    }

    func confirmRepair(_ item: CloudRepair) {
        guard let sync, repair != nil else { return }
        run("正在备份、补传 SaveGameInfo 并回读核对…", canCancel: false) { [self] in
            snapshot = try await sync.confirmRepair(item)
            repair = nil
            local = try sync.store.slots()
            message = item.downloadsCopy ? "修复成功。Steam 回读核对一致，已下载到本机。" :
                "修复成功。Steam 回读核对一致。已保留本机进度，请重新比较。"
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
        guard canLeave else { return }
        if busy {
            // Wait for the same task to clear its challenge and close any partial
            // session before dismissing either host. The inline Cancel stays here.
            leaveAfterCancellation = true
            cancel()
            cancellable = false
            message = "正在取消登录…"
            return
        }
        run("正在退出…", canCancel: false) { [self] in
            await service?.close()
            finish()
        }
    }
}

private struct CloudPanel: View {
    @ObservedObject var model: CloudPanelModel
    @State private var approval: CloudPlan?
    @State private var confirmingRepair = false
    @Environment(\.dynamicTypeSize) private var typeSize

    var body: some View {
        GeometryReader { screen in
            let compact = screen.size.height < 460
            let splitLogin = compact && screen.size.width >= 590 && !typeSize.isAccessibilitySize
            VStack(spacing: 0) {
                HStack {
                    Button(action: model.leave) {
                        Label(model.connected ? "退出登录" : "返回", systemImage: "chevron.left")
                    }
                    .disabled(!model.canLeave)
                    Spacer(minLength: 8)
                    if model.connected {
                        Button(action: model.refresh) { Label("刷新清单", systemImage: "arrow.clockwise") }
                            .disabled(model.busy)
                    }
                }
                .buttonStyle(CloudButtonStyle(compact: true))
                .padding(.horizontal, 16).padding(.vertical, compact ? 4 : 8)
                GeometryReader { area in
                    ScrollView {
                        VStack(spacing: compact ? 12 : 18) {
                            heading
                            if model.busy {
                                working
                            } else if model.connected {
                                notice
                                if let item = model.repair { repairView(item) }
                                else if let match = model.comparison { detail(match) }
                                else { farms }
                                note("archivebox.fill", "换设备前请先过夜保存并退出游戏。备份保存在「文件 → Stardew → Steam云存档备份」。")
                            } else {
                                login(split: splitLogin)
                            }
                        }
                        .padding(.horizontal, 28).padding(.vertical, compact ? 20 : 30)
                        .background { CloudBoard() }
                        .frame(maxWidth: splitLogin && !model.connected && !model.busy ? 720 : 520)
                        .padding(.horizontal, 14).padding(.vertical, compact ? 8 : 20)
                        .frame(maxWidth: .infinity, minHeight: area.size.height)
                    }
                    .scrollBounceBehavior(.basedOnSize)
                    .id(model.busy ? "working" : model.comparison?.slot.name ?? (model.connected ? "list" : "login"))
                }
            }
        }
        .background {
            GeometryReader { canvas in
                let name = canvas.size.width > canvas.size.height ? "ValleyWide" : "ValleyTall"
                Image(uiImage: UIImage(named: name) ?? UIImage())
                    .resizable().interpolation(.none).scaledToFill()
                    .frame(width: canvas.size.width, height: canvas.size.height)
                    .clipped()
                    .overlay(Color(red: 0.06, green: 0.16, blue: 0.28).opacity(0.13))
                    .accessibilityHidden(true)
            }.ignoresSafeArea()
        }
        .foregroundStyle(CloudTheme.ink)
        .tint(CloudTheme.pine)
        .preferredColorScheme(.light)
    }

    private var heading: some View {
        VStack(spacing: 10) {
            HStack(spacing: 10) {
                CloudEmblem()
                Text("Steam 云存档").multilineTextAlignment(.center)
            }
            .font(.system(.title, design: .rounded, weight: .heavy))
            .accessibilityAddTraits(.isHeader)
            if model.connected {
                Label(model.accountName, systemImage: "person.crop.circle.fill")
                    .font(.subheadline.weight(.semibold)).foregroundStyle(CloudTheme.pine)
                    .accessibilityLabel("Steam 账号，\(model.accountName)").privacySensitive()
            }
        }
    }

    private var notice: some View {
        let caution = model.warning && !model.busy
        return HStack(alignment: .firstTextBaseline, spacing: 9) {
            if caution { Image(systemName: "exclamationmark.triangle.fill").accessibilityHidden(true) }
            Text(model.message).fixedSize(horizontal: false, vertical: true)
        }
        .font(.body.weight(.medium))
        .foregroundStyle(caution ? CloudTheme.rust : CloudTheme.ink)
        .multilineTextAlignment(caution ? .leading : .center)
        .padding(caution ? 12 : 0)
        .background(caution ? Color.white.opacity(0.6) : Color.clear, in: .rect(cornerRadius: 9))
    }

    private func login(split: Bool) -> some View {
        let layout = split ? AnyLayout(HStackLayout(spacing: 18)) : AnyLayout(VStackLayout(spacing: 16))
        return layout {
            VStack(spacing: 12) {
                notice.padding(.bottom, 4)
                Button { model.login(password: false) } label: {
                    Label("扫码登录", systemImage: "qrcode.viewfinder")
                }.buttonStyle(CloudButtonStyle(primary: true))
                Button { model.login(password: true) } label: {
                    Label("账号登录", systemImage: "person.fill")
                }.buttonStyle(CloudButtonStyle())
            }
            Divider().overlay(CloudTheme.bark.opacity(0.3))
            VStack(alignment: .leading, spacing: 12) {
                note("lock.shield.fill", "第三方客户端直连 Steam，仅本次登录有效。")
                note("externaldrive.fill", "仅同步所选农场的主存档和 SaveGameInfo。日间续玩和备份留在本机。")
                note("puzzlepiece.extension.fill", "读取模组存档前，请核对两端的模组和配置。")
            }
        }
    }

    private func note(_ icon: String, _ text: String) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 10) {
            Image(systemName: icon).frame(width: 19).foregroundStyle(CloudTheme.bark).accessibilityHidden(true)
            Text(text).fixedSize(horizontal: false, vertical: true)
        }.font(.subheadline).frame(maxWidth: .infinity, alignment: .leading)
    }

    @ViewBuilder private var working: some View {
        if let qr = model.qr {
            Image(uiImage: qr).interpolation(.none).resizable().scaledToFit()
                .frame(maxWidth: 240).padding(12).background(.white)
                .privacySensitive().accessibilityLabel("Steam 登录二维码")
        } else {
            ProgressView().controlSize(.large)
        }
        notice
        if let url = model.link {
            Button {
                UIApplication.shared.open(url, options: [.universalLinksOnly: true])
            } label: { Label("打开 Steam 确认", systemImage: "arrow.up.right.square") }
                .buttonStyle(CloudButtonStyle(primary: true))
        }
        if model.cancellable {
            Button("取消", action: model.cancel).buttonStyle(CloudButtonStyle())
        }
    }

    private var farms: some View {
        LazyVStack(spacing: 10) {
            ForEach(model.rows, id: \.self) { slot in
                Button { model.compare(slot) } label: {
                    HStack(spacing: 12) {
                        Image(systemName: "leaf.fill").foregroundStyle(CloudTheme.pine).accessibilityHidden(true)
                        VStack(alignment: .leading, spacing: 5) {
                            Text(verbatim: slot.name).font(.headline)
                            Text(model.location(slot)).font(.subheadline).foregroundStyle(CloudTheme.bark)
                        }
                        Spacer(minLength: 0)
                        Image(systemName: "chevron.right").foregroundStyle(CloudTheme.bark).accessibilityHidden(true)
                    }
                    .padding(14).frame(maxWidth: .infinity, alignment: .leading)
                    .background(.white.opacity(0.66), in: .rect(cornerRadius: 10))
                    .contentShape(Rectangle())
                }.buttonStyle(.plain)
            }
        }
    }

    private func progress(_ title: String, _ icon: String, _ farm: CloudFarm?, _ color: Color) -> some View {
        VStack(alignment: .leading, spacing: 7) {
            Label(title, systemImage: icon).font(.headline).foregroundStyle(color)
            if let progress = farm?.progress {
                Text(progress.dateLabel).monospacedDigit()
                Text("\(progress.gold.formatted()) 金").monospacedDigit().fontWeight(.semibold)
            } else {
                Text("无存档").foregroundStyle(CloudTheme.bark)
            }
        }
        .font(.subheadline)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .padding(12).background(.white.opacity(0.66), in: .rect(cornerRadius: 10))
        .accessibilityElement(children: .combine)
    }

    @ViewBuilder private func repairView(_ item: CloudRepair) -> some View {
        Text(verbatim: item.farm.slot.name).font(.title3.bold()).multilineTextAlignment(.center)
        progress("Steam 主存档", "icloud.fill", item.farm, CloudTheme.lake)
            .fixedSize(horizontal: false, vertical: true)
        let effect = item.downloadsCopy ? "核对成功后将下载完整存档到本机。" : "本机已有存档，将保留本机进度。"
        note("doc.badge.plus", "只补传缺少的 SaveGameInfo，保留 Steam 主存档和其他农场。\(effect)")
        Button { confirmingRepair = true } label: {
            Label(item.downloadsCopy ? "修复并下载到本机" : "补齐云端存档", systemImage: "icloud.and.arrow.up")
        }
        .buttonStyle(CloudButtonStyle(primary: true))
        .alert("确认修复这个农场？", isPresented: $confirmingRepair) {
            Button("取消", role: .cancel) {}
            Button("确认修复") { model.confirmRepair(item) }
        } message: {
            Text("\(item.farm.slot.name)\n\(item.farm.progress.summary)\n只向 Steam 补传 SaveGameInfo。\(effect)")
        }
        Button("返回农场列表", action: model.refresh).font(.headline).frame(minHeight: 44)
    }

    @ViewBuilder private func detail(_ match: CloudComparison) -> some View {
        Text(verbatim: match.slot.name).font(.title3.bold()).multilineTextAlignment(.center)
        let layout = typeSize.isAccessibilitySize ? AnyLayout(VStackLayout(spacing: 10)) : AnyLayout(HStackLayout(spacing: 10))
        layout {
            progress("本机", "iphone", match.local, CloudTheme.pine)
            progress("Steam", "icloud.fill", match.cloud, CloudTheme.lake)
        }.fixedSize(horizontal: false, vertical: true)
        VStack(spacing: 10) {
            if match.plan == .receive || match.plan == .conflict {
                Button { approval = .receive } label: {
                    Label(match.local == nil ? "下载到本机" : "用云端进度替换本机", systemImage: "arrow.down.to.line")
                }.buttonStyle(CloudButtonStyle(primary: match.plan == .receive))
            }
            if match.plan == .send || match.plan == .conflict {
                if match.writable {
                    Button { approval = .send } label: {
                        Label(match.cloud == nil ? "上传到 Steam" : "用本机进度替换云端", systemImage: "arrow.up.to.line")
                    }.buttonStyle(CloudButtonStyle(primary: match.plan == .send))
                } else { note("lock.fill", "此 Steam 存档目录只支持读取。") }
            }
            if match.plan == .same && match.writable {
                Button { approval = .same } label: {
                    Label("本次过夜自动上传并开始游戏", systemImage: "play.fill")
                }.buttonStyle(CloudButtonStyle(primary: true))
                note("moon.stars.fill", "请在标题页加载这个农场。退出应用后需重新授权，离线进度可在下次登录后比较并补传。")
            }
        }
        Button("返回农场列表", action: model.refresh).font(.headline).frame(minHeight: 44)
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
