import Foundation

@main struct DirectoryChecks {
    static func main() async throws {
        for code: Int32 in [-1001,-1003,-1004,-1005,-1006,-1009,502,503,504] {
            precondition(LabNetwork.retryable(code))
        }
        for code: Int32 in [-999,-1200,-1202,-1203,400,401,403,429,601,605] {
            precondition(!LabNetwork.retryable(code))
        }
        precondition(LabNetwork.diagnostic(URLError(.notConnectedToInternet)) == -1009)
        precondition(LabNetwork.diagnostic(URLError(.serverCertificateUntrusted)) == -1202)
        precondition(LabNetwork.diagnostic(SteamError.noServersAvailable) == 601)
        precondition(LabNetwork.diagnostic(SteamError.rateLimited) == 429)
        precondition(LabNetwork.diagnostic(SteamError.authenticationFailed("do not record this")) == 0)
        for url in ["http://api.steampowered.com/ISteamDirectory/GetCMListForConnect/v1/","https://api.steampowered.com/IAuthenticationService/","https://example.invalid/ISteamDirectory/GetCMListForConnect/"] {
            do {
                _ = try await LabNetwork.directory(URLRequest(url:URL(string:url)!))
                preconditionFailure()
            }catch let e as DirectoryFailure { precondition(e.code==605) }
        }
        print("PASS: bounded retries, diagnostic codes and endpoint restrictions")
    }
}
