"""Generate small, version-checked host changes. The imported checkout stays read-only."""
from pathlib import Path
from hashlib import sha256
import sys
src,out=map(Path,sys.argv[1:])
s=src.read_text()
def swap(a,b,count=1):
    global s
    if s.count(a)!=count:raise SystemExit(f"Wrong revision: {a!r}")
    s=s.replace(a,b)
if src.name=='DepotDownloader.swift':
    if sha256(src.read_bytes()).hexdigest()!='071de001050985e4c81c70c54fdc58e52b3e6abcf3a7a949959a9d64703f7da9':
        raise SystemExit("Review new upstream before building.")
    start=s.index('        var hosts: [String] = []',s.index('    private func contentServers(appID:'))
    end=s.index('    nonisolated static func usableContentHost',start)
    s=s[:start]+'''        try await LabRoutes.discover(session, appID)
    }

'''+s[end:]
    # Re-check real bytes on resume; a failed query must not erase any pending hints.
    swap('let done = JournalWriter.load(journalURL)', """if FileManager.default.fileExists(atPath:journalURL.path) {
                try FileManager.default.removeItem(at:journalURL)
            }
            let done = JournalWriter.load(journalURL)""")
    swap('let hostPoolSize = 6','let hostPoolSize = 8')
    swap('let attemptsPerChunk = 5','let attemptsPerChunk = 8')
    swap('var attempt = 0, offline = 0','var attempt = 0, offline = 0\n        var tried = Set<String>()')
    swap('let host = order[(attempt + offline) % order.count]','''if tried.count >= order.count { tried.removeAll(keepingCapacity:true) }
            let host = LabRoutes.shared.choose(order, avoiding:tried)
            tried.insert(host)
            let began = LabRoutes.now()
            var payloadBytes = 0\n            var networkTime=0.0\n            defer { LabRoutes.shared.release(host) }''')
    swap('let encrypted = try await download(url)', '''let encrypted = try await download(url, timeout: attempt < 3 ? 8 : 18)
                payloadBytes = encrypted.count\n                networkTime=LabRoutes.now()-began''')
    swap('lastError = error\n                // Without a network','''lastError = error
                LabRoutes.shared.failure(host,timeout:(error as? URLError)?.code == .timedOut,code:Int(LabNetwork.diagnostic(error)))
                // Without a network''')
    swap('if offline < offlineWaits, let code =','if (tried.count >= order.count || order.count == 1), offline < offlineWaits, let code =')
    swap('if attempt < attempts { try await Task.sleep(nanoseconds: UInt64(attempt) * 400_000_000) }','if attempt < attempts && tried.count >= order.count { try await Task.sleep(nanoseconds: UInt64(attempt) * 400_000_000) }')
    swap('guard data.count == Int(chunk.uncompressedSize) else', 'guard data.count == Int(chunk.uncompressedSize), sha1(data) == chunk.sha else')
    swap('plan.health.recordSuccess(host)' ,'''plan.health.recordSuccess(host)
            LabRoutes.shared.success(host,bytes:payloadBytes,elapsed:networkTime,switched:tried.count>1)''')
    swap('func download(_ urlString: String)', 'func download(_ urlString: String, timeout: Double = 12)')
    swap('let (data, response) = try await http.data(from: url)', '''#if LAB_LOOPBACK_TEST
        guard url.scheme=="http",url.host=="127.0.0.1" else {throw DirectoryFailure(code:620)}
        #else
        guard LabRoutes.shared.approved(url) else {throw DirectoryFailure(code:620)}
        #endif
        let (initial,reply)=try await StrictContentTransport.session.data(for: URLRequest(url:url, timeoutInterval:timeout))
        guard reply.url==url else {throw DirectoryFailure(code:620)}
        let data:Data,response:URLResponse
        if let http=reply as? HTTPURLResponse,[301,302,303,307,308].contains(http.statusCode) {
            guard let location=http.value(forHTTPHeaderField:"Location"),
                  let next=Mainland.delivery(location,from:url) else {throw DirectoryFailure(code:622)}
            LabRoutes.shared.redirected()
            (data,response)=try await StrictContentTransport.session.data(for:URLRequest(url:next,timeoutInterval:timeout))
            guard response.url==next else{throw DirectoryFailure(code:622)}
        }else{data=initial;response=reply}''')
    swap('config.httpMaximumConnectionsPerHost = 8','''config.httpMaximumConnectionsPerHost = 6
        config.httpCookieStorage = nil
        config.urlCredentialStorage = nil''')
    # Never write the Steam account ID to appmanifests in a resumable sandbox.
    swap('steamID: accountID,','steamID: 0,',2)
    swap('var accountID: UInt64 = 0','')
    swap('if session.steamID != 0 { accountID = session.steamID }','')
elif src.name=='SteamCloud.swift':
    # Only the wire types and single-entry ZIP reader. No desktop paths, login or sync policy.
    if sha256(src.read_bytes()).hexdigest()!='3b1ccd2a678c8e4078fbcf8a339abe5ea58f2fc174a6dd21c70b0c70a544d738':
        raise SystemExit("Review changed Steam Cloud messages upstream.")
    def section(start, end):
        i = s.index(start)
        return s[i:s.index(end, i)]
    s = (section('// SPDX-License-Identifier', '// MARK: - Where a cloud path')
         + section('struct SteamCloudDownloadInfo', '    private static let http: URLSession')
         + section('    /// The first entry of a ZIP archive', '    /// Fetches one cloud file') + '}\n'
         + section('struct SteamCloudUploadBlock: Sendable', 'extension SteamCloudTransfer'))
    # An invalid prefix must never turn an existing save into an apparently empty slot.
    swap('listing.files = raw.map { entry in', 'listing.files = try raw.map { entry in')
    swap('if let index = entry.prefixIndex, prefixes.indices.contains(index) { file.prefix = prefixes[index] }',
         'if let index = entry.prefixIndex { guard prefixes.indices.contains(index) else { throw SteamFileError.invalid("prefix index") }; file.prefix = prefixes[index] }')
elif src.name=='SteamProtocol.swift':
    swap('enum SteamServiceMethod: String {','enum SteamServiceMethod: String {\n    case mainlandDirectory = "ContentServerDirectory.GetServersForSteamPipe#1"')
elif src.name=='SteamConnection.swift':
    if sha256(src.read_bytes()).hexdigest()!='c9bc73e6c3d65bcdb6895f8b7e4830fbf6f561e02224a18d2709d988eb38f063':
        raise SystemExit("Review changed SteamConnection upstream.")
    swap('let once = PingResumeOnce()',"""let once = PingResumeOnce()
                // A WebSocket handshake can otherwise outlive the URL timeout.
                // Share Madeira's single-resume guard with the real Ping response.
                DispatchQueue.global(qos:.utility).asyncAfter(deadline:.now()+8) {
                    guard once.claim() else {return}
                    task.cancel(with:.goingAway,reason:nil)
                    cont.resume(throwing:URLError(.timedOut))
                }""")
elif src.name=='SteamAuthAPI.swift':
    swap('try await URLSession.shared.data(for: request)', 'try await LabSignInHTTP.send(request)')
else:raise SystemExit('unexpected source')
out.write_text(s)
