import Foundation
import UIKit

// No cookie jar, WebView, third-party relay or redirect. Use the same policy for QR.
final class LabSignInHTTP: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
    private static func makeSession(_ timeout: TimeInterval) -> URLSession {
        let c=URLSessionConfiguration.ephemeral
        c.urlCache=nil;c.httpCookieStorage=nil;c.httpShouldSetCookies=false;c.urlCredentialStorage=nil
        c.timeoutIntervalForResource = timeout
        return URLSession(configuration:c,delegate:LabSignInHTTP(),delegateQueue:nil)
    }
    private static let connection = makeSession(30)
    private static let sockets = makeSession(900)
    func urlSession(_ session:URLSession,task:URLSessionTask,willPerformHTTPRedirection response:HTTPURLResponse,
                    newRequest request:URLRequest,completionHandler:@escaping (URLRequest?)->Void){completionHandler(nil)}
    static func qrSocket(_ endpoint: String) throws -> URLSessionWebSocketTask {
        guard PublicDirectory.qrServers().contains(endpoint),
              let url = URL(string: "wss://\(endpoint)/cmsocket/") else { throw URLError(.unsupportedURL) }
        return sockets.webSocketTask(with: url, protocols: ["steamdataport"])
    }
    static func send(_ request:URLRequest) async throws -> (Data,URLResponse) {
        guard let url=request.url,url.scheme=="https",url.host=="api.steampowered.com",url.port==nil,
              url.user==nil,url.password==nil,url.path.hasPrefix("/IAuthenticationService/") else {
            throw URLError(.unsupportedURL)
        }
        return try await connection.data(for:request)
    }
}

typealias LabAuth = (refreshToken:String,accessToken:String,accountName:String)

@MainActor final class AccountSheet {
    private weak var parent:UIViewController?
    private weak var sheet:UIAlertController?
    private var waiting:CheckedContinuation<LabAuth,Error>?
    private var request:Task<Void,Never>?
    private var poll:Task<Void,Never>?
    private let service=SteamCredentialAuth()
    private(set) var awaitingApproval=false
    init(_ root:UIViewController){parent=root}

    func login() async throws -> LabAuth {
        try Task.checkCancellation()
        return try await withCheckedThrowingContinuation { c in
            waiting=c
            let box=UIAlertController(title:"Steam 账号登录",message:"这是第三方实验版。使用 Steam 账号名登录，验证请求直连 Steam，不保存密码。也可返回扫码。",preferredStyle:.alert)
            box.addTextField { field in
                field.placeholder="Steam 账号名";field.textContentType = .username
                field.autocorrectionType = .no;field.autocapitalizationType = .none
                field.spellCheckingType = .no;field.keyboardType = .asciiCapable
            }
            box.addTextField { field in
                field.placeholder="密码";field.isSecureTextEntry=true;field.textContentType = .password
            }
            let submit=UIAlertAction(title:"登录",style:.default){ [weak self,weak box] _ in
                guard let self, let fields=box?.textFields, fields.count==2,self.waiting != nil else {return}
                let name=(fields[0].text ?? "").trimmingCharacters(in:.whitespacesAndNewlines)
                let password=fields[1].text ?? ""
                fields.forEach{$0.text=nil}
                self.sheet=nil
                guard !name.isEmpty,!password.isEmpty else { self.complete(.failure(SteamError.invalidCredentials));return }
                self.request=Task { @MainActor [weak self] in
                    guard let self, self.waiting != nil else {return}
                    do {
                        let guardInfo=try await self.service.begin(username:name,password:password)
                        try Task.checkCancellation()
                        self.request=nil
                        if let guardInfo {
                            guard guardInfo.codeType != nil || guardInfo.canApprove else {throw SteamError.authenticationFailed("Approval unavailable")}
                            self.awaitingApproval=guardInfo.canApprove
                            try await self.ask(guardInfo, retry:false)
                        }
                        try Task.checkCancellation()
                        guard self.waiting != nil else {return}
                        self.poll=Task { [weak self] in
                            guard let self else {return}
                            do {self.complete(.success(try await self.service.pollForTokens()))}
                            catch {self.complete(.failure(error))}
                        }
                    }catch{self.complete(.failure(error))}
                }
            }
            box.addAction(submit);box.preferredAction=submit
            present(box)
        }
    }

    private func ask(_ options:SteamGuardPrompt,retry:Bool) async throws {
        // A password alert can still be in its dismissal animation.
        while parent?.presentedViewController != nil || UIApplication.shared.applicationState != .active {
            guard waiting != nil,parent != nil else {throw CancellationError()}
            try await Task.sleep(nanoseconds:100_000_000)
        }
        guard waiting != nil else {throw CancellationError()}
        var message=retry ? "没有通过验证，请重新输入。\n" : ""
        if let type=options.codeType {message += type == .device ? "请输入 Steam 手机令牌验证码。" : "请输入 Steam 发送到邮箱的验证码。"}
        if options.canApprove {message += "\n也可以在 Steam 应用或邮件里批准本次登录。"}
        let box=UIAlertController(title:"Steam 令牌验证",message:message,preferredStyle:.alert)
        if let type=options.codeType {
            box.addTextField{ f in
                f.placeholder="验证码"; f.textContentType = .oneTimeCode;f.isSecureTextEntry=true
                f.autocapitalizationType = .allCharacters;f.autocorrectionType = .no
                f.keyboardType = .asciiCapable
            }
            let submit=UIAlertAction(title:"验证",style:.default){ [weak self,weak box] _ in
                guard let self,self.waiting != nil else {return}
                let code=box?.textFields?.first?.text ?? ""
                box?.textFields?.first?.text=nil;self.sheet=nil
                self.request=Task { [weak self] in
                    guard let self, self.waiting != nil else {return}
                    do {
                        if code.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty {try await self.ask(options,retry:true);return}
                        try await self.service.submitSteamGuardCode(code,type:type)
                    } catch SteamError.authenticationFailed {
                        do {try await self.ask(options,retry:true)}catch{self.complete(.failure(error))}
                    } catch {self.complete(.failure(error))}
                }
            }
            box.addAction(submit);box.preferredAction=submit
        }
        present(box)
    }
    private func present(_ box:UIAlertController) {
        guard let parent,parent.viewIfLoaded?.window != nil,waiting != nil,
              parent.presentedViewController == nil else {complete(.failure(CancellationError()));return}
        sheet=box
        box.addAction(UIAlertAction(title:"取消",style:.cancel){ [weak self] _ in self?.cancel() })
        parent.present(box,animated:true)
    }
    func cancel(){complete(.failure(CancellationError()))}
    private func complete(_ result:Result<LabAuth,Error>){
        guard let c=waiting else {return}
        waiting=nil
        request?.cancel();request=nil;poll?.cancel();poll=nil
        awaitingApproval=false
        sheet?.textFields?.forEach{$0.text=nil}
        sheet?.dismiss(animated:false)
        sheet=nil
        c.resume(with:result)
    }
}
