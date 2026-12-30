#if !STARDUO_CLOUD_ONLY
import Foundation
import UIKit
import BackgroundTasks

// Permitted job is limited to one download initiated in this app. No periodic
// launches, silent audio, location or authentication in the background.
@MainActor final class LabContinuation {
    static let shared = LabContinuation()
    private let id = (Bundle.main.bundleIdentifier ?? "") + ".transfer.game"
    private var registered=false, pending=false, finished=false
    private var held: BGTask?
    private var grace:UIBackgroundTaskIdentifier = .invalid
    private(set) var mode:Int32=0
    private(set) var expired=false
    private var units:Int64=0
    func register() {
        if #available(iOS 26.0,*), !registered {
            registered=BGTaskScheduler.shared.register(forTaskWithIdentifier:id,using:.main) { task in
                MainActor.assumeIsolated { self.accept(task) }
            }
        }
    }
    @available(iOS 26.0,*) private func accept(_ task:BGTask) {
        guard pending, !expired, !finished, held==nil, let t=task as? BGContinuedProcessingTask else {
            task.setTaskCompleted(success:false)
            return
        }
        pending=false;held=t;mode=2
        t.progress.totalUnitCount=1000
        t.progress.completedUnitCount=units
        t.expirationHandler={ [weak self,weak t] in
            Task { @MainActor in
                guard let self,let t,self.held === t else {return}
                self.expire()
            }
        }
        endGrace()
    }
    func start() {
        finished=false;expired=false;units=0;mode=1
        if #available(iOS 26.0,*), registered, UIApplication.shared.applicationState == .active {
            let request=BGContinuedProcessingTaskRequest(identifier:id,title:"准备星露谷物语",subtitle:"从 Steam 下载并校验文件")
            request.strategy = .fail
            pending=true
            do {try BGTaskScheduler.shared.submit(request)}
            catch {pending=false}
        }
    }
    func enterBackground() {
        if mode==1 && grace == .invalid && !expired {
            grace=UIApplication.shared.beginBackgroundTask(withName:"保存 Steam 下载进度"){
                Task { @MainActor in
                    if self.grace != .invalid {self.expire()}
                }
            }
            if grace == .invalid {expire()}
        }
    }
    func endGrace(){
        if grace != .invalid {
            let token=grace;grace = .invalid
            UIApplication.shared.endBackgroundTask(token)
        }
    }
    func report(_ next:Int64){
        units=max(units,min(next,999))
        if #available(iOS 26.0,*),let t=held as? BGContinuedProcessingTask {
            t.progress.completedUnitCount=units
        }
    }
    private func expire() {
        expired=true
        SteamHost.shared.cancel()
        finish(false)
    }
    func finish(_ success:Bool){
        if success {report(999)}
        if pending {
            pending=false
            BGTaskScheduler.shared.cancel(taskRequestWithIdentifier:id)
        }
        finished=true
        if let task=held {
            task.expirationHandler=nil;held=nil
            if #available(iOS 26.0,*),success,let t=task as? BGContinuedProcessingTask {
                t.progress.completedUnitCount=1000
            }
            task.setTaskCompleted(success:success)
        }
        mode=0
        endGrace()
    }
}
@_cdecl("sd_lab_register_bg") @MainActor public func registerBG(){LabContinuation.shared.register()}
@_cdecl("sd_lab_background") @MainActor public func background() -> Int32 {
    let c=LabContinuation.shared
    if c.mode==0 {return 0}
    SteamHost.shared.meter.markBackground(true,now:LabRoutes.now())
    c.enterBackground()
    return c.mode
}
@_cdecl("sd_lab_bg") @MainActor public func bgStatus() -> Int32 {
    let c=LabContinuation.shared
    return c.expired ? -1:c.mode
}
@_cdecl("sd_lab_finish") @MainActor public func finishBG(_ success:Int32){LabContinuation.shared.finish(success != 0)}
@_cdecl("sd_lab_progress") @MainActor public func reportProgress(_ units:Int32){ LabContinuation.shared.report(Int64(units)) }
@_cdecl("sd_lab_meter") @MainActor public func readMeter(_ index:Int32)->Int64 { SteamHost.shared.meter.value(index) }
#endif
