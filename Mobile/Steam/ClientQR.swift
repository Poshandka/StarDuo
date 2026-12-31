import Foundation

// Public pre-login service methods only. Passwords and signed-in RPCs use separate paths.
enum QRWire {
    enum Method: String {
        case begin = "BeginAuthSessionViaQR"
        case poll = "PollAuthSessionStatus"
    }
    static let limit = 1 << 20

    static func hello() -> Data {
        SteamMessageCodec.encodeClientMessage(eMsg: .clientHello,
            body: CMsgClientHello(protocolVersion: 65581).serialize())
    }

    static func request(_ method: Method, body: Data, job: UInt64) -> Data {
        var header = CMsgProtoBufHeader()
        header.targetJobName = "Authentication.\(method.rawValue)#1"
        header.jobidSource = job
        var payload = body
        if method == .begin {
            // The client service expects device_details (field 3), not the flat Web form.
            var device = CAuthentication_BeginAuthSessionViaQR_Request()
            device.deviceFriendlyName = "StarDuo iOS"
            device.platformType = 1
            var envelope = ProtobufEncoder()
            envelope.writeBytes(fieldNumber: 3, value: device.serialize())
            payload = envelope.data
        }
        return SteamMessageCodec.encode(eMsg: .authService, header: header, body: payload)
    }

    static func response(_ frame: Data, job: UInt64, nested: Bool = false) throws -> Data? {
        guard (8...limit).contains(frame.count) else { throw SteamError.invalidMessage }
        let packet = try SteamMessageCodec.decode(frame)
        guard packet.isProtobuf else { throw SteamError.invalidMessage }
        if packet.rawEMsg == EMsg.multi.rawValue {
            guard !nested else { throw SteamError.invalidMessage }
            let multi = try CMsgMulti.deserialize(from: packet.body)
            let size = Int(multi.sizeUnzipped)
            guard size <= limit else { throw SteamError.invalidMessage }
            let bytes: Data
            if size == 0 {
                bytes = multi.messageBody
            } else {
                guard let data = multi.messageBody.gunzip(expectedSize: size), data.count == size
                    else { throw SteamError.invalidMessage }
                bytes = data
            }
            var offset = 0
            var matched: Data?
            for _ in 0..<64 {
                if offset == bytes.count { return matched }
                guard offset + 4 <= bytes.count else { throw SteamError.invalidMessage }
                let length = Int(bytes.withUnsafeBytes {
                    $0.loadUnaligned(fromByteOffset: offset, as: UInt32.self).littleEndian
                })
                offset += 4
                guard length >= 8, offset + length <= bytes.count else { throw SteamError.invalidMessage }
                let part = bytes.subdata(in: offset..<(offset + length))
                if let data = try response(part, job: job, nested: true) {
                    guard matched == nil else { throw SteamError.invalidMessage }
                    matched = data
                }
                offset += length
            }
            guard offset == bytes.count else { throw SteamError.invalidMessage }
            return matched
        }
        guard packet.rawEMsg == EMsg.serviceMethodResponse.rawValue,
              packet.header.jobidTarget == job else { return nil }
        switch packet.header.eresult {
        case 1: return packet.body
        case 20, 48: throw SteamError.connectionFailed("TryAnotherCM")
        default: throw SteamAuthAPI.error(for: UInt32(clamping: packet.header.eresult))
        }
    }

    static func validate(_ data: Data, for method: Method) throws {
        switch method {
        case .begin:
            let value = try CAuthentication_BeginAuthSessionViaQR_Response.deserialize(from: data)
            guard value.clientID != 0, !value.requestID.isEmpty, (1...60).contains(value.interval),
                  EntitlementGate.allowedLink(value.challengeURL) != nil else { throw SteamError.invalidMessage }
        case .poll:
            let value = try CAuthentication_PollAuthSessionStatus_Response.deserialize(from: data)
            guard value.newChallengeURL.isEmpty || EntitlementGate.allowedLink(value.newChallengeURL) != nil
                else { throw SteamError.invalidMessage }
        }
    }
}

@MainActor final class ClientQR: SteamQRAuth {
    private var socket: URLSessionWebSocketTask?
    private var candidates = PublicDirectory.qrServers()
    private var attempts = 0
    private var webSession = false
    private(set) var connectedServers: [String] = []

    override func cancel() {
        socket?.cancel(with: .goingAway, reason: nil)
        socket = nil
        webSession = false
        connectedServers = []
        super.cancel()
    }

    override func callSteamAuthAPI(method: String, body: Data) async throws -> Data {
        guard let method = QRWire.Method(rawValue: method) else { throw SteamError.invalidMessage }
        try Task.checkCancellation()
        // Only the outer, bounded CloudRetry may re-enter begin. After showing a
        // code, never move its request ID to a different endpoint or start over.
        if method == .begin {
            guard socket == nil && !webSession else { throw SteamError.invalidMessage }
            webSession = attempts >= 2 || candidates.isEmpty
        }
        if method == .begin && !webSession {
            let server = candidates.removeFirst()
            attempts += 1
            let ws = try LabSignInHTTP.qrSocket(server)
            ws.maximumMessageSize = QRWire.limit
            socket = ws
            connectedServers = [server] + candidates
            ws.resume()
        }
        if webSession {
            let data = try await super.callSteamAuthAPI(method: method.rawValue, body: body)
            try QRWire.validate(data, for: method)
            return data
        }
        guard let ws = socket else { throw SteamError.disconnected }
        var expired = false
        let timer = Task {
            try await Task.sleep(nanoseconds: method == .begin ? 8_000_000_000 : 20_000_000_000)
            expired = true
            ws.cancel(with: .goingAway, reason: nil)
        }
        defer { timer.cancel() }
        do {
            return try await withTaskCancellationHandler {
                if method == .begin { try await ws.send(.data(QRWire.hello())) }
                let job = UInt64.random(in: 1...UInt64(Int64.max))
                try await ws.send(.data(QRWire.request(method, body: body, job: job)))
                for _ in 0..<8 {
                    guard case .data(let frame) = try await ws.receive() else { throw SteamError.invalidMessage }
                    try Task.checkCancellation()
                    if let data = try QRWire.response(frame, job: job) {
                        try QRWire.validate(data, for: method)
                        return data
                    }
                }
                throw SteamError.invalidMessage
            } onCancel: {
                ws.cancel(with: .goingAway, reason: nil)
            }
        } catch {
            cancel()
            try Task.checkCancellation()
            if expired { throw SteamError.connectionTimeout }
            let failure = error as NSError
            if failure.domain == NSPOSIXErrorDomain && [Int(ENOTCONN), Int(ECONNRESET), Int(EPIPE)].contains(failure.code) {
                throw SteamError.disconnected
            }
            // A poll may have consumed approval. Do not replay it over the Web API.
            if failure.domain == NSURLErrorDomain { throw SteamCMTransportPolicy.sanitized(error) }
            throw error
        }
    }
}
