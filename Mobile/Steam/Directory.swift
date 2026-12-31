import Foundation

// Only the public GET is retryable. Login, account queries and downloads do not use this helper.
struct DirectoryFailure: Error { let code: Int32 }
enum LabNetwork {
    static func diagnostic(_ error: Error) -> Int32 {
        if let typed = error as? DirectoryFailure { return typed.code }
        let ns = error as NSError
        if ns.domain == NSURLErrorDomain { return Int32(clamping: ns.code) }
        guard let known = error as? SteamError else { return 0 }
        switch known {
        case .checksumMismatch: return 623
        case .invalidCredentials: return 610
        case .accountDisabled: return 611
        case .authSessionExpired: return 612
        case .contentHTTP(let status), .contentRefused(let status):return Int32(clamping:status)
        case .connectionTimeout: return -1001
        case .noServersAvailable: return 601
        case .connectionFailed: return 602
        case .transportFailed(let domain,let code) where domain == NSURLErrorDomain:
            return Int32(clamping: code)
        case .rateLimited: return 429
        case .qrCodeExpired: return 603
        case .insufficientDiskSpace: return 604
        default: return 0
        }
    }
    static func retryable(_ code: Int32) -> Bool {
        switch code {
        case -1001, -1003, -1004, -1005, -1006, -1009, 502, 503, 504: return true
        default: return false
        }
    }
    static func directory(_ request: URLRequest) async throws -> (Data,URLResponse) {
        guard request.httpMethod=="GET",request.url?.scheme=="https",
              request.url?.host=="api.steampowered.com",
              request.url?.path.hasPrefix("/ISteamDirectory/GetCMListForConnect/")==true
        else { throw DirectoryFailure(code: 605) }
        let offline=ProcessInfo.processInfo.environment["LAB_TEST"]=="offline-net"
        try Task.checkCancellation()
        if !offline, let route = PublicDirectory.fromQR(request.url) { return route }
        if !offline,let recent=PublicDirectory.read(request.url,ageLimit:120) {return recent}
        for attempt in 0..<2 {
            try Task.checkCancellation()
            let config = URLSessionConfiguration.ephemeral
            config.requestCachePolicy = .reloadIgnoringLocalCacheData
            config.urlCache = nil
            config.httpCookieStorage = nil
            config.httpShouldSetCookies = false
            config.urlCredentialStorage = nil
            config.waitsForConnectivity = attempt>0
            config.timeoutIntervalForRequest = 6
            config.timeoutIntervalForResource = 9
            #if targetEnvironment(simulator)
            if ProcessInfo.processInfo.environment["LAB_TEST"] == "offline-net" {
                config.protocolClasses = [Offline.self]
            }
            #endif
            let s=URLSession(configuration:config)
            defer {s.invalidateAndCancel()}
            do {
                let (data,response)=try await s.data(for:request)
                try Task.checkCancellation()
                guard let http=response as? HTTPURLResponse,response.url?.host==request.url?.host,
                      response.url?.scheme=="https" else{throw DirectoryFailure(code:605)}
                guard http.statusCode==200 else{throw DirectoryFailure(code:Int32(http.statusCode))}
                guard let clean=PublicDirectory.sanitize(data) else {throw DirectoryFailure(code:601)}
                PublicDirectory.remember(clean)
                return (clean,response)
            } catch {
                try Task.checkCancellation()
                let code=diagnostic(error)
                guard retryable(code) else{throw error}
                if !offline,code != -1009,let cached=PublicDirectory.read(request.url,ageLimit:24*3600) {return cached}
                guard attempt==0 else{throw error}
                try await Task.sleep(nanoseconds: 850_000_000)
            }
        }
        throw DirectoryFailure(code: 601)
    }
}
