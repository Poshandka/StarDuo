import Foundation

// Steam supplies signed, single-purpose requests. No cookies, credentials, redirects or URL logging.
final class CloudHTTP: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
    private static let session: URLSession = {
        let config = URLSessionConfiguration.ephemeral
        config.urlCache = nil
        config.httpCookieStorage = nil
        config.httpShouldSetCookies = false
        config.urlCredentialStorage = nil
        config.timeoutIntervalForRequest = 45
        config.timeoutIntervalForResource = 150
        return URLSession(configuration: config, delegate: CloudHTTP(), delegateQueue: nil)
    }()

    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) {
        completionHandler(nil)
    }

    static func request(_ address: URL?, _ headers: [(name: String, value: String)]) throws -> URLRequest {
        let domains = ["steamcontent.com", "steamserver.net", "steamstatic.com", "steampowered.com",
                       "steamusercontent.com", "steamcloud.com"]
        let buckets = ["steamcloud-sgp.oss-accelerate.aliyuncs.com", "steamcloud-hkg.oss-accelerate.aliyuncs.com",
                       "steamcloud-hk.storage.googleapis.com", "steamcloud-taiwan.storage.googleapis.com"]
        guard let url = address, let host = url.host?.lowercased(), url.scheme == "https",
              url.user == nil, url.password == nil, url.fragment == nil, url.port == nil || url.port == 443,
              domains.contains(where: { host.hasSuffix("." + $0) }) || buckets.contains(host) else {
            throw CloudFailure.transport
        }
        var request = URLRequest(url: url)
        for (name, value) in headers {
            let header = name.lowercased()
            if header == "host" {
                try cloudCheck([host, host + ":443"].contains(value.lowercased()), .transport)
                continue
            }
            try cloudCheck(!["proxy-authorization", "proxy-connection", "cookie", "transfer-encoding"].contains(header) &&
                           !name.contains(":") && name.rangeOfCharacter(from: .controlCharacters) == nil &&
                           value.rangeOfCharacter(from: .controlCharacters) == nil, .transport)
            request.setValue(value, forHTTPHeaderField: name)
        }
        return request
    }

    static func download(_ info: SteamCloudDownloadInfo, _ entry: SteamCloudFile) async throws -> Data {
        try cloudCheck(!info.encrypted && info.fileSize <= CloudFarm.limit &&
                       info.rawSize == entry.size && entry.size <= CloudFarm.limit, .integrity)
        let req = try request(info.url, info.headers)
        let (temp, response) = try await session.download(for: req)
        defer { try? FileManager.default.removeItem(at: temp) }
        guard let http = response as? HTTPURLResponse, http.url == req.url else { throw CloudFailure.transport }
        if [502, 503, 504].contains(http.statusCode) { throw SteamError.contentHTTP(http.statusCode) }
        try cloudCheck(http.statusCode == 200, .transport)
        let size = try temp.resourceValues(forKeys: [.fileSizeKey]).fileSize
        try cloudCheck((size ?? Int.max) <= CloudFarm.limit, .integrity)
        let wire = try Data(contentsOf: temp)
        if wire.starts(with: [0x50, 0x4b, 0x03, 0x04]) {
            guard let data = SteamCloudTransfer.unzipFirstEntry(wire, rawSize: Int(entry.size))
            else { throw CloudFailure.integrity }
            return data
        }
        return wire
    }

    static func validate(_ blocks: [SteamCloudUploadBlock], count: Int) throws {
        try cloudCheck(!blocks.isEmpty && blocks.count <= 32, .transport)
        var cursor: UInt64 = 0
        for block in blocks {
            _ = try request(block.url, block.headers)
            try cloudCheck([0, 3, 4].contains(block.method), .transport)
            if !block.explicitBody.isEmpty { continue }
            try cloudCheck(block.offset == cursor && block.length <= UInt64(count) - cursor, .transport)
            cursor += block.length
        }
        try cloudCheck(cursor == count, .transport)
    }

    static func upload(_ file: Data, blocks: [SteamCloudUploadBlock]) async throws {
        try validate(blocks, count: file.count)
        for block in blocks {
            try Task.checkCancellation()
            var req = try request(block.url, block.headers)
            req.httpMethod = block.method == 3 ? "POST" : "PUT"
            let payload = block.explicitBody.isEmpty
                ? file.subdata(in: Int(block.offset)..<Int(block.offset + block.length)) : block.explicitBody
            let (_, response) = try await session.upload(for: req, from: payload)
            try cloudCheck((200..<300).contains((response as? HTTPURLResponse)?.statusCode ?? 0) &&
                           response.url == req.url, .transport)
        }
    }
}
