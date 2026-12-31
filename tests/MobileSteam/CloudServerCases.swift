import Foundation

// Exercise the pinned server selector with a local Steam-shaped directory.
// A fresh session per retry would go back to the same first server.
enum Fixture {
    static func directory(_ request: URLRequest) async throws -> (Data, URLResponse) {
        let endpoints = ["a.steamserver.net:443", "b.steamserver.net:443", "c.steamserver.net:443"]
        let data = try JSONSerialization.data(withJSONObject:
            ["response": ["serverlist": endpoints.map { ["endpoint": $0] }]])
        let response = HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!
        return (PublicDirectory.sanitize(data)!, response)
    }
}

@main @MainActor struct CloudServerCases {
    static func main() async throws {
        let servers = CMServerList(keepsList: false)
        var seen = Set<String>()
        try await CloudRetry.run(notice: { precondition($0 == seen.count) }) {
            let server = try await servers.getServer()
            precondition(seen.insert(server.endpoint).inserted)
            if seen.count == 1 {
                // Connected, but reading the cloud manifest timed out.
                await servers.markSuccess(endpoint: server.endpoint)
                throw SteamError.connectionTimeout
            }
            if seen.count == 2 {
                await servers.markFailed(endpoint: server.endpoint)
                throw URLError(.networkConnectionLost)
            }
        }
        precondition(seen.count == 3)
        print("PASS: three distinct CM endpoints across a timed-out read and a lost connection")
    }
}
