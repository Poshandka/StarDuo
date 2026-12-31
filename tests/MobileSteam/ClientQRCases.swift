import Foundation

@main @MainActor struct ClientQRCases {
    static func reply(_ job: UInt64, _ status: Int32, _ data: Data) -> Data {
        var header = CMsgProtoBufHeader()
        header.jobidTarget = job
        header.eresult = status
        return SteamMessageCodec.encode(eMsg: .serviceMethodResponse, header: header, body: data)
    }
    static func bundle(_ frames: [Data], tail: Data = Data(), size: UInt32 = 0) -> Data {
        var bytes = Data()
        for frame in frames {
            var length = UInt32(frame.count).littleEndian
            bytes.append(Data(bytes: &length, count: 4))
            bytes.append(frame)
        }
        var outer = ProtobufEncoder()
        outer.writeUInt32(fieldNumber: 1, value: size)
        outer.writeBytes(fieldNumber: 2, value: bytes + tail)
        return SteamMessageCodec.encodeClientMessage(eMsg: .multi, body: outer.data)
    }
    static func reject(_ action: () throws -> Void) {
        do { try action(); fatalError("unexpectedly accepted") } catch {}
    }
    static func main() async throws {
        let sign = ClientQR()
        sign.cancel()
        do {
            _ = try await sign.callSteamAuthAPI(method: "PollAuthSessionStatus", body: Data())
            fatalError("poll without a live session")
        } catch SteamError.disconnected {}
        let job: UInt64 = 27
        let poll = Data([8, 23])
        let hello = try SteamMessageCodec.decode(QRWire.hello())
        precondition(hello.rawEMsg == 9805 && hello.isProtobuf)
        let start = try SteamMessageCodec.decode(QRWire.request(.begin, body: Data(), job: job))
        precondition(start.rawEMsg == 9804 && start.header.jobidSource == job)
        precondition(start.header.targetJobName == "Authentication.BeginAuthSessionViaQR#1")
        var device = ProtobufDecoder(start.body)
        guard try device.readTag()?.fieldNumber == 3, try !device.readBytes().isEmpty else { fatalError() }
        let next = try SteamMessageCodec.decode(QRWire.request(.poll, body: poll, job: job))
        precondition(next.body == poll && next.header.targetJobName == "Authentication.PollAuthSessionStatus#1")
        let good = reply(job, 1, poll)
        let unrelated = reply(88, 5, Data())
        let a = try QRWire.response(unrelated, job: job)
        let b = try QRWire.response(bundle([unrelated, good]), job: job)
        precondition(a == nil && b == poll)
        for frame in [Data(), bundle([good, good]), bundle([good], tail: Data([0])),
                      bundle([bundle([good])]), bundle([], size: UInt32.max), reply(job, 0, poll)] {
            reject { _ = try QRWire.response(frame, job: job) }
        }
        for (status, retry) in [(48, true), (20, true), (84, false), (5, false), (27, false)] {
            do { _ = try QRWire.response(reply(job, Int32(status), Data()), job: job); fatalError() }
            catch { precondition(CloudRetry.transient(error) == retry) }
        }
        func challenge(_ link: String, _ interval: Float) -> Data {
            var msg = ProtobufEncoder()
            msg.writeUInt64(fieldNumber: 1, value: 45)
            msg.writeString(fieldNumber: 2, value: link)
            msg.writeBytes(fieldNumber: 3, value: Data([33]))
            msg.writeFixed32(fieldNumber: 4, value: interval.bitPattern)
            return msg.data
        }
        let qr = "https://s.team/q/1/2"
        try QRWire.validate(challenge(qr, 5), for: .begin)
        try QRWire.validate(Data(), for: .poll)
        reject { try QRWire.validate(challenge(qr, .infinity), for: .begin) }
        reject { try QRWire.validate(challenge("https://invalid.test/q/1/2", 5), for: .poll) }
        reject { try QRWire.validate(Data(), for: .begin) }
        reject { _ = try LabSignInHTTP.qrSocket("fake.steamserver.net@bad.example:443") }
        let url = URL(string: "https://api.steampowered.com/ISteamDirectory/GetCMListForConnect/v1/")!
        precondition(PublicDirectory.fromQR(url) == nil && PublicDirectory.qrServers().count >= 2)
        try await PublicDirectory.$preferred.withValue(["a.steamserver.net:443", "evil.test:443"]) {
            let (data, _) = try await LabNetwork.directory(URLRequest(url: url))
            let text = String(decoding: data, as: UTF8.self)
            precondition(text.contains("a.steamserver.net:443") && !text.contains("evil"))
            precondition(PublicDirectory.fromQR(URL(string:"https://evil.test/")) == nil)
        }
        precondition(PublicDirectory.fromQR(url) == nil)
        print("PASS: QR CM method/hello, correlation, bounded batches, refusal, rotation and scoped directory")
    }
}
