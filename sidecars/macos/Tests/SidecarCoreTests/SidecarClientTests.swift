import Foundation
import Testing
@testable import SidecarCore

/// A stub server. Records what the client sent so the request shape can be asserted — the point of
/// a second implementation is to catch contract drift, which only works if the request itself is
/// checked rather than just the happy-path response.
final class StubTransport: HTTPTransport, @unchecked Sendable {
    var status: Int
    var body: Data
    var headers: [String: String]?
    private(set) var lastRequest: URLRequest?

    init(status: Int = 200, json: [String: Any] = [:], headers: [String: String]? = nil) {
        self.status = status
        self.body = (try? JSONSerialization.data(withJSONObject: json)) ?? Data()
        self.headers = headers
    }

    init(status: Int = 200, rawBody: Data, headers: [String: String]? = nil) {
        self.status = status
        self.body = rawBody
        self.headers = headers
    }

    func send(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        lastRequest = request
        let response = HTTPURLResponse(
            url: request.url!, statusCode: status, httpVersion: nil, headerFields: headers)!
        return (body, response)
    }

    func download(_ request: URLRequest, to destination: URL) async throws -> HTTPURLResponse {
        lastRequest = request
        try body.write(to: destination)
        return HTTPURLResponse(url: request.url!, statusCode: status, httpVersion: nil, headerFields: nil)!
    }

    func upload(_ request: URLRequest, fromFile file: URL) async throws -> (Data, HTTPURLResponse) {
        try await send(request)
    }

    var sentJSON: [String: Any] {
        guard
            let body = lastRequest?.httpBody,
            let object = try? JSONSerialization.jsonObject(with: body) as? [String: Any]
        else { return [:] }
        return object
    }
}

@Suite("Pairing")
struct PairingTests {
    private let capabilities = SidecarCapabilities.provenToday(name: "Test Mac")

    @Test("a successful pairing returns the credential")
    func pairSucceeds() async throws {
        let transport = StubTransport(status: 200, json: [
            "workerId": 7, "credential": "abc123", "protocolVersion": 1,
        ])

        let result = try await SidecarClient(transport: transport)
            .pair(serverAddress: "localhost:8787", pin: "12345678", capabilities: capabilities)

        #expect(result.workerId == 7)
        #expect(result.credential == "abc123")
        #expect(result.protocolVersion == 1)
    }

    @Test("capabilities are sent as names, never ordinals")
    func capabilitiesAreNamed() async throws {
        let transport = StubTransport(status: 200, json: [
            "workerId": 1, "credential": "c", "protocolVersion": 1,
        ])

        _ = try await SidecarClient(transport: transport)
            .pair(serverAddress: "localhost:8787", pin: "12345678", capabilities: capabilities)

        // Guards the contract from both sides. If either end ever reverts to an integer, this
        // fails rather than silently misreporting what this machine can do.
        #expect(transport.sentJSON["vmaf"] as? String == "None")
        #expect(transport.sentJSON["vmaf"] as? Int == nil)
    }

    @Test("the advertised protocol range is sent so the server can negotiate")
    func sendsProtocolRange() async throws {
        let transport = StubTransport(status: 200, json: [
            "workerId": 1, "credential": "c", "protocolVersion": 1,
        ])

        _ = try await SidecarClient(transport: transport)
            .pair(serverAddress: "localhost:8787", pin: "12345678", capabilities: capabilities)

        #expect(transport.sentJSON["protocolMinimum"] as? Int == WorkerProtocol.minimum)
        #expect(transport.sentJSON["protocolMaximum"] as? Int == WorkerProtocol.maximum)
    }

    @Test("this build claims no capability it cannot prove")
    func claimsNothingUnproven() async throws {
        // No encoders are bundled, so reporting any would invite work this app cannot do. Zero
        // concurrency reads as drained on the server, which is the honest state.
        let proven = SidecarCapabilities.provenToday(name: "Test Mac")

        #expect(proven.videoEncoders.isEmpty)
        #expect(proven.hardwareDecoders.isEmpty)
        #expect(proven.vmaf == .none)
        #expect(proven.maxConcurrency == 0)
    }

    @Test("a rejected PIN surfaces the server's own wording")
    func rejectedPin() async throws {
        let transport = StubTransport(status: 401, json: [
            "code": "worker.pairing.tooManyAttempts",
            "error": "That pairing code was entered incorrectly too many times and is no longer valid. Generate a new one.",
        ])

        await #expect(throws: SidecarError.pairingRejected(
            reason: "That pairing code was entered incorrectly too many times and is no longer valid. Generate a new one."
        )) {
            try await SidecarClient(transport: transport)
                .pair(serverAddress: "localhost:8787", pin: "00000000", capabilities: capabilities)
        }
    }

    @Test("an incompatible protocol is reported as such, not as a bad PIN")
    func incompatibleProtocol() async throws {
        let transport = StubTransport(status: 409, json: [
            "code": "worker.protocol.incompatible",
            "error": "The worker requires a newer protocol than this build speaks.",
        ])

        await #expect(throws: SidecarError.protocolIncompatible(
            reason: "The worker requires a newer protocol than this build speaks."
        )) {
            try await SidecarClient(transport: transport)
                .pair(serverAddress: "localhost:8787", pin: "12345678", capabilities: capabilities)
        }
    }

    @Test("the feature being switched off is distinguished from a bad code")
    func remoteWorkersOff() async throws {
        let transport = StubTransport(status: 403, json: [
            "code": "workers.disabled",
            "error": "Remote workers are turned off. Enable them in Settings to pair a sidecar.",
        ])

        await #expect(throws: SidecarError.remoteWorkersDisabled(
            reason: "Remote workers are turned off. Enable them in Settings to pair a sidecar."
        )) {
            try await SidecarClient(transport: transport)
                .pair(serverAddress: "localhost:8787", pin: "12345678", capabilities: capabilities)
        }
    }
}

@Suite("Heartbeat")
struct HeartbeatTests {
    @Test("a check-in presents the credential as a bearer token")
    func sendsBearer() async throws {
        let transport = StubTransport(status: 200, json: [
            "workerId": 3, "protocolVersion": 1, "heartbeatIntervalSeconds": 30,
        ])

        let result = try await SidecarClient(transport: transport).heartbeat(
            serverAddress: "localhost:8787", credential: "secret", freeScratchBytes: 0, maxConcurrency: 0)

        #expect(transport.lastRequest?.value(forHTTPHeaderField: "Authorization") == "Bearer secret")
        #expect(result.heartbeatInterval == 30)
        // An older server says nothing about draining, which reads as not draining.
        #expect(result.draining == false)
    }

    @Test("a check-in from a server on a newer release carries the page to update from")
    func carriesUpdate() async throws {
        let transport = StubTransport(status: 200, json: [
            "workerId": 3, "protocolVersion": 2, "heartbeatIntervalSeconds": 30,
            "updateVersion": "0.2.16",
            "updateUrl": "https://github.com/Jellman86/optimisarr/releases/tag/v0.2.16",
        ])

        let result = try await SidecarClient(transport: transport).heartbeat(
            serverAddress: "localhost:8787", credential: "secret", freeScratchBytes: 0, maxConcurrency: 0)

        #expect(result.update?.version == "0.2.16")
        #expect(result.update?.releasePage.absoluteString
            == "https://github.com/Jellman86/optimisarr/releases/tag/v0.2.16")
    }

    @Test("an update link to anywhere but the project's releases is ignored")
    func refusesForeignUpdateLinks() async throws {
        // The menu opens this in a browser. A server, or anything pretending to be one, must not be
        // able to make that browser go somewhere else.
        for url in ["http://github.com/Jellman86/optimisarr/releases/tag/v0.2.16",
                    "https://example.com/Jellman86/optimisarr/releases/tag/v0.2.16",
                    "https://github.com/someone/else/releases/tag/v0.2.16",
                    "https://github.com/Jellman86/optimisarr/releases/../../evil"] {
            let transport = StubTransport(status: 200, json: [
                "workerId": 3, "protocolVersion": 2, "heartbeatIntervalSeconds": 30,
                "updateVersion": "0.2.16", "updateUrl": url,
            ])
            let result = try await SidecarClient(transport: transport).heartbeat(
                serverAddress: "localhost:8787", credential: "secret", freeScratchBytes: 0, maxConcurrency: 0)
            #expect(result.update == nil, "accepted \(url)")
        }
    }

    @Test("a current sidecar, or an older server, hears of no update")
    func noUpdate() async throws {
        let transport = StubTransport(status: 200, json: [
            "workerId": 3, "protocolVersion": 2, "heartbeatIntervalSeconds": 30,
        ])
        let result = try await SidecarClient(transport: transport).heartbeat(
            serverAddress: "localhost:8787", credential: "secret", freeScratchBytes: 0, maxConcurrency: 0)
        #expect(result.update == nil)
    }

    @Test("a renewal says where the job is, in the server's names")
    func renewCarriesProgress() async throws {
        let transport = StubTransport(status: 200)

        try await SidecarClient(transport: transport).renew(
            serverAddress: "localhost:8787", credential: "secret", leaseId: "lease-1",
            progress: .encoding(encodedSeconds: 42.5))

        let body = try #require(transport.lastRequest?.httpBody)
        let json = try #require(JSONSerialization.jsonObject(with: body) as? [String: Any])
        #expect(json["stage"] as? String == "Encoding")
        #expect(json["encodedSeconds"] as? Double == 42.5)
        #expect(transport.lastRequest?.value(forHTTPHeaderField: "Content-Type") == "application/json")
    }

    @Test("a renewal with nothing to report sends no body, as older sidecars did")
    func renewWithoutProgress() async throws {
        let transport = StubTransport(status: 200)

        try await SidecarClient(transport: transport).renew(
            serverAddress: "localhost:8787", credential: "secret", leaseId: "lease-1")

        #expect(transport.lastRequest?.httpBody == nil)
    }

    @Test("a revoked credential is reported distinctly so the app can stop using it")
    func revoked() async throws {
        let transport = StubTransport(status: 401, json: [
            "code": "worker.credential.invalid", "error": "Unknown or revoked worker credential.",
        ])

        await #expect(throws: SidecarError.credentialRejected) {
            try await SidecarClient(transport: transport).heartbeat(
                serverAddress: "localhost:8787", credential: "stale", freeScratchBytes: 0, maxConcurrency: 0)
        }
    }

    @Test("a nonsensical interval cannot become a tight polling loop")
    func guardsAgainstZeroInterval() async throws {
        let transport = StubTransport(status: 200, json: [
            "workerId": 3, "protocolVersion": 1, "heartbeatIntervalSeconds": 0,
        ])

        let result = try await SidecarClient(transport: transport).heartbeat(
            serverAddress: "localhost:8787", credential: "secret", freeScratchBytes: 0, maxConcurrency: 0)

        #expect(result.heartbeatInterval >= 5)
    }

    @Test("heartbeat ships spooled macOS operational logs and clears acknowledged lines")
    func shipsDeviceLogsOnHeartbeat() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("optimisarr-mac-devlog-\(UUID().uuidString)", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: dir) }

        final class RecordingTransport: HTTPTransport, @unchecked Sendable {
            let lock = NSLock()
            var paths: [String] = []
            var bodies: [Data] = []
            func send(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
                let path = request.url?.path ?? ""
                lock.withLock {
                    paths.append(path)
                    bodies.append(request.httpBody ?? Data())
                }
                let payload: [String: Any] = path == "/api/workers/heartbeat"
                    ? ["workerId": 6, "protocolVersion": 17, "heartbeatIntervalSeconds": 15, "logLevel": "Normal"]
                    : ["acknowledged": 2]
                let data = try JSONSerialization.data(withJSONObject: payload)
                let response = HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!
                return (data, response)
            }
            func download(_ request: URLRequest, to destination: URL) async throws -> HTTPURLResponse { fatalError() }
            func upload(_ request: URLRequest, fromFile file: URL) async throws -> (Data, HTTPURLResponse) { fatalError() }
        }

        let spool = DeviceLogSpool(directory: dir)
        spool.write(level: .info, category: "session", code: "sidecar.restored", text: "Restored pairing")
        spool.write(level: .warning, category: "storage", code: "sidecar.lowSpace", text: "Low scratch space")

        let transport = RecordingTransport()
        let client = SidecarClient(transport: transport, log: JobLogSpool(directory: nil), deviceLog: spool)
        _ = try await client.heartbeat(serverAddress: "localhost:8787", credential: "secret", freeScratchBytes: 1024, maxConcurrency: 1)

        #expect(transport.paths == ["/api/workers/heartbeat", "/api/workers/log"])
        let body = try JSONSerialization.jsonObject(with: transport.bodies[1]) as? [String: Any]
        #expect((body?["sessionId"] as? String)?.isEmpty == false)
        #expect((body?["lines"] as? [[String: Any]])?.count == 2)
        #expect(spool.next() == nil)
    }

    @Test("device log shipping backs off silently on an older server returning 404")
    func backsOffWhenServerReturns404() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("optimisarr-mac-devlog-404-\(UUID().uuidString)", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: dir) }

        let spool = DeviceLogSpool(directory: dir)
        spool.serverWants("Normal")
        spool.write(level: .info, category: "session", code: "sidecar.status", text: "Connected")

        let transport = StubTransport(status: 404, json: [:])
        let client = SidecarClient(transport: transport, log: JobLogSpool(directory: nil), deviceLog: spool)
        await client.sendDeviceLog(serverAddress: "localhost:8787", credential: "secret", limit: 3)
        await client.sendDeviceLog(serverAddress: "localhost:8787", credential: "secret", limit: 3)

        #expect(!spool.wanted)
    }

    @Test("macOS session status transitions spool deduplicated operational logs")
    @MainActor
    func sessionStatusTransitionsSpoolToDeviceLog() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("optimisarr-mac-status-\(UUID().uuidString)", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: dir) }

        let spool = DeviceLogSpool(directory: dir)
        spool.serverWants("Normal")
        let client = SidecarClient(transport: StubTransport(status: 200, json: [:]), log: JobLogSpool(directory: nil), deviceLog: spool)
        let session = SidecarSession(client: client)

        session.status = .connected(workerId: 6, lastCheckIn: Date())
        session.status = .connected(workerId: 6, lastCheckIn: Date().addingTimeInterval(15))
        session.status = .unreachable(reason: "Server timed out")
        session.status = .unreachable(reason: "Server timed out")

        let batch = try #require(spool.next())
        #expect(batch.lines.count == 2)
        #expect(batch.lines[0].contains("Connected"))
        #expect(batch.lines[1].contains("Server timed out"))
    }

    @Test("lease artwork fetch accepts bounded images and silently ignores missing or oversized responses")
    func fetchArtworkHandlesValidMissingAndOversizedResponses() async {
        let jpeg = Data([0xff, 0xd8, 0xff, 0xe0, 0x00, 0x10, 0xff, 0xd9])
        let ok = StubTransport(status: 200, rawBody: jpeg, headers: ["Content-Type": "image/jpeg; charset=binary"])
        let client = SidecarClient(transport: ok, log: JobLogSpool(directory: nil), deviceLog: DeviceLogSpool(directory: nil))
        let fetched = await client.fetchArtwork(serverAddress: "localhost:8787", credential: "secret", leaseId: "lease-1")
        #expect(fetched == jpeg)
        #expect(ok.lastRequest?.url?.path == "/api/workers/leases/lease-1/artwork")
        #expect(ok.lastRequest?.value(forHTTPHeaderField: "Authorization") == "Bearer secret")

        let notFound = SidecarClient(
            transport: StubTransport(status: 404, rawBody: Data(), headers: ["Content-Type": "application/json"]),
            log: JobLogSpool(directory: nil), deviceLog: DeviceLogSpool(directory: nil))
        #expect(await notFound.fetchArtwork(serverAddress: "localhost:8787", credential: "secret", leaseId: "lease-1") == nil)

        let wrongType = SidecarClient(
            transport: StubTransport(status: 200, rawBody: jpeg, headers: ["Content-Type": "text/html"]),
            log: JobLogSpool(directory: nil), deviceLog: DeviceLogSpool(directory: nil))
        #expect(await wrongType.fetchArtwork(serverAddress: "localhost:8787", credential: "secret", leaseId: "lease-1") == nil)

        let oversized = SidecarClient(
            transport: StubTransport(status: 200, rawBody: Data(repeating: 0xab, count: SidecarClient.maximumArtworkBytes + 1), headers: ["Content-Type": "image/jpeg"]),
            log: JobLogSpool(directory: nil), deviceLog: DeviceLogSpool(directory: nil))
        #expect(await oversized.fetchArtwork(serverAddress: "localhost:8787", credential: "secret", leaseId: "lease-1") == nil)
    }
}

@Suite("Server address")
struct EndpointTests {
    @Test("a schemeless address is assumed to be http, because this is a LAN tool")
    func assumesHttp() throws {
        let url = try SidecarClient.endpoint("192.168.1.10:8787", "/api/workers/pair")
        #expect(url.absoluteString == "http://192.168.1.10:8787/api/workers/pair")
    }

    @Test("an explicit scheme is respected")
    func keepsExplicitScheme() throws {
        let url = try SidecarClient.endpoint("https://optimisarr.example.com", "/api/workers/pair")
        #expect(url.absoluteString == "https://optimisarr.example.com/api/workers/pair")
    }

    @Test("a trailing slash does not produce a doubled path")
    func stripsTrailingSlash() throws {
        let url = try SidecarClient.endpoint("http://host:8787///", "/api/workers/heartbeat")
        #expect(url.absoluteString == "http://host:8787/api/workers/heartbeat")
    }

    @Test("an empty address is refused rather than guessed at", arguments: ["", "   "])
    func refusesEmpty(address: String) throws {
        #expect(throws: SidecarError.invalidServerAddress) {
            try SidecarClient.endpoint(address, "/api/workers/pair")
        }
    }
}
