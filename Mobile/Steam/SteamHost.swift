// Research-only host. No login on launch. QR and optional Steam account, in memory.
import Foundation
import UIKit

#if targetEnvironment(simulator)
// Refuse just this application's directory request for the offline test. No device settings are changed.
final class Offline: URLProtocol {
    override class func canInit(with request:URLRequest) -> Bool { request.url?.host == "api.steampowered.com" }
    override class func canonicalRequest(for request:URLRequest) -> URLRequest { request }
    override func startLoading(){ client?.urlProtocol(self, didFailWithError:URLError(.notConnectedToInternet)) }
    override func stopLoading() {}
}
#endif

@MainActor
final class SteamHost {
    static func prepareConnection() {
        URLCache.shared = URLCache(memoryCapacity: 0, diskCapacity: 0, diskPath: nil)
        SteamLANSetting.enabled = false
        // Only PublicDirectory supplies cached hosts. It enforces TLS names and bounded lifetime.
        UserDefaults.standard.removeObject(forKey:"swiftsteam_cm_servers_websocket")
    }

    #if !STARDUO_CLOUD_ONLY
    static let shared = SteamHost()
    var state: Int32 = 0
    var percent: Int32 = 0
    var diagnostic: Int32 = 0
    var meter=TransferMeter()
    fileprivate var nodeReport=Data()
    private var account: AccountSheet?
    private var work: Task<Void,Never>?
    private var challenge: SteamQRAuth?
    private weak var image: UIImageView?
    private var session: SteamSession?
    private var stage: Int32 = 0
    private var appLink: URL?
    private var openingSteam=false

    func openApp(){
        guard state==3, !openingSteam, let url = appLink else { return }
        openingSteam=true
        UIApplication.shared.open(url,options:[.universalLinksOnly:true]) { [weak self] opened in
            if !opened { self?.openingSteam=false; self?.appLink=nil }
        }
    }
    func canOpen() -> Bool { state==3 && appLink != nil && !openingSteam }
    func shouldWait() -> Bool { (openingSteam && state==3) || (state==9 && account?.awaitingApproval==true) }
    func returned() {
        openingSteam=false
        meter.markBackground(false,now:LabRoutes.now())
        LabContinuation.shared.endGrace()
    }


    func cancel() {
        guard let work else { return }
        work.cancel()
        account?.cancel()
        image?.image = nil
        appLink=nil
        challenge?.cancel()
        session?.disconnect()
        SteamSignIn.transient = nil
        state = 8
    }
    func start(_ view: UIImageView?, directory: String, testOnly: Bool, password:Bool) {
        guard work == nil else { return }
        image = view
        percent = 0
        diagnostic = 0
        nodeReport=Data()
        meter=TransferMeter();LabRoutes.shared.reset()
        state = 1
        work = Task { @MainActor in
            let outcome: Int32
            do { outcome = try await self.run(directory, testOnly, password) }
            catch {
                self.diagnostic = LabNetwork.diagnostic(error)
                outcome = Task.isCancelled || error is CancellationError ? -9 : -self.stage
            }
            self.image?.image = nil
            self.challenge?.cancel()
            self.challenge = nil
            self.account?.cancel();self.account=nil
            self.appLink=nil; self.openingSteam=false
            SteamSignIn.transient = nil
            await self.session?.suspend()
            self.session?.logoff()
            self.session = nil
            self.state = Task.isCancelled ? -9 : outcome
            self.work = nil
        }
    }

    private func run(_ directory: String, _ testOnly: Bool, _ password: Bool) async throws -> Int32 {
        stage = 1
        Self.prepareConnection()
        // Steam QR auth uses HTTPS directly. Defer the directory until the authenticated
        // connection needs it. A successful check still needs a real handshake and Ping.
        if testOnly {
            // Report the public directory independently. A working CM connection
            // does not constitute a successful content server selection.
            async let check=NodeCheck.run()
            var connectionError:Error?
            do {
                try await CMServerList().refreshServerList()
                try Task.checkCancellation()
                stage=13
                state=7
                let cm=SteamConnection()
                do {try await cm.connect()} catch {connectionError=error}
                await cm.disconnect()
            } catch {connectionError=error}
            try Task.checkCancellation()
            let (list,report)=try await check
            nodeReport=try JSONEncoder().encode(report)
            LabRoutes.shared.configured(list,forDownload:false)
            if let error=connectionError {throw error}
            return 11
        }
        #if targetEnvironment(simulator)
        return -12
        #else
        stage = 10
        guard let image else { return -2 }
        let dir = URL(fileURLWithPath: directory, isDirectory: true)
        stage = 2
        let auth:LabAuth
        if password {
            state=9
            guard let root=image.window?.rootViewController else {return -2}
            let entry=AccountSheet(root)
            account=entry
            auth=try await entry.login()
            account=nil
        } else {
            state = 2
            let qr = SteamQRAuth()
            challenge = qr
            qr.onNewChallenge = { [weak self,weak image] next, url in
                self?.appLink=EntitlementGate.allowedLink(url)
                image?.image = next
            }
            let first = try await qr.beginQRAuth()
            try Task.checkCancellation()
            if case .showingQR(_, let url)=qr.authState { appLink=EntitlementGate.allowedLink(url) }
            image.image = first
            state = 3
            auth = try await qr.pollForConfirmation()
            qr.cancel();challenge=nil
        }
        try Task.checkCancellation()
        image.image = nil
        appLink=nil
        // Never begin an authenticated download while our experiment is in the background.
        while UIApplication.shared.applicationState != .active {
            try await Task.sleep(nanoseconds:200_000_000)
        }
        try Task.checkCancellation()
        guard !auth.accountName.isEmpty && !auth.refreshToken.isEmpty else { return -2 }
        SteamSignIn.transient = (auth.accountName, auth.refreshToken)
        stage = 3
        state = 4
        let link = SteamSession()
        session = link
        try await link.connectAndLogin()
        try Task.checkCancellation()
        guard link.connectionState == .authenticated else { return -3 }
        let fetch = SteamLibraryFetcher(session: link)
        let owned = try await fetch.ownedAppIDs().contains(EntitlementGate.app)
        try Task.checkCancellation()
        guard owned else { return -4 }
        stage = 5
        state = 5
        guard let game = try await fetch.fetchInstallInfo(appID: EntitlementGate.app) else { return -5 }
        guard EntitlementGate.allows(owned: owned, id: game.appID, buildID: game.branchBuildID,
              branch: game.branch, folder: game.installDir, hasWindows: game.supportsWindows && !game.installDepots().isEmpty)
        else { return -6 }
        try Task.checkCancellation()
        stage = 7
        state = 6
        LabContinuation.shared.start()
        // One bounded recovery with new directory/authorization, never retry a login.
        for pass in 0...1 {
            try Task.checkCancellation()
            meter.round=pass;meter.lastBackground=nil
            stage=10
            try LabTransfer.prepare(dir)
            stage=7
            let loader = DepotDownloader(session:link)
            do {
                let result = try await loader.install(game, steamApps:dir) { [weak self] p in
                    guard let self else {return}
                    self.meter.observe(p,background:UIApplication.shared.applicationState == .background)
                    self.percent=Int32(100*min(1,max(0,p.fraction)))
                    LabContinuation.shared.report(Int64(850*p.fraction))
                }
                try Task.checkCancellation()
                return Self.validate(result,in:dir,app:game.appID)
            } catch {
                try Task.checkCancellation()
                guard pass==0, LabNetwork.retryable(LabNetwork.diagnostic(error)) else {throw error}
                meter.round=1
                try await Task.sleep(nanoseconds:2_000_000_000)
            }
        }
        return -7
        #endif
    }
    private static func validate(_ folder:URL,in dir:URL,app:UInt32)->Int32 {
        guard folder.standardizedFileURL.path == dir.appendingPathComponent("common/Stardew Valley").standardizedFileURL.path,
              SteamInstallFiles.buildID(appID: Int(app), steamApps: dir) == Int(EntitlementGate.build)
        else { return -8 }
        return 10
    }
    #endif
}

#if !STARDUO_CLOUD_ONLY
// Only public, allowlisted host labels and measurements cross this boundary.
@_cdecl("sd_lab_nodes")
@MainActor public func readNodeReport(_ to:UnsafeMutablePointer<UInt8>?,_ capacity:Int32)->Int32 {
    let data=SteamHost.shared.nodeReport
    if let to, Int(capacity)>=data.count {data.copyBytes(to:to,count:data.count)}
    return Int32(data.count)
}

// No credential, request URL or account name crosses the C ABI.
@_cdecl("sd_lab_begin")
@MainActor public func begin(_ view: UnsafeMutableRawPointer?, _ directory: UnsafePointer<CChar>, _ probe: Int32) {
    SteamHost.shared.start(view.map { Unmanaged<UIImageView>.fromOpaque($0).takeUnretainedValue() },
                           directory: String(cString: directory), testOnly: probe == 1, password:probe == 2)
}
@_cdecl("sd_lab_poll")
@MainActor public func poll(_ value: UnsafeMutablePointer<Int32>) -> Int32 {
    value.pointee = SteamHost.shared.percent
    return SteamHost.shared.state
}
@_cdecl("sd_lab_cancel")
@MainActor public func stop() { SteamHost.shared.cancel() }

@_cdecl("sd_lab_open")
@MainActor public func openSteam() { SteamHost.shared.openApp() }
@_cdecl("sd_lab_app_ok")
@MainActor public func appOK() -> Int32 { SteamHost.shared.canOpen() ? 1 : 0 }
@_cdecl("sd_lab_away")
@MainActor public func away() -> Int32 { SteamHost.shared.shouldWait() ? 1 : 0 }
@_cdecl("sd_lab_return")
@MainActor public func returned() { SteamHost.shared.returned() }


@_cdecl("sd_lab_detail")
@MainActor public func detailCode() -> Int32 { SteamHost.shared.diagnostic }
#endif
