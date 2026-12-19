import Foundation
import Testing
@testable import SidecarCore

/// A server that takes log lines, or answers with a chosen status, or cannot be reached.
private final class LogServer: HTTPTransport, @unchecked Sendable {
    private let gate = NSLock()
    /// Nil is a server that cannot be reached.
    var status: Int? = 200
    var reply: [String: Any] = [:]
    private(set) var requests: [String] = []
    private var received: [String: [[String: Any]]] = [:]

    func lines(_ lease: String) -> [[String: Any]] {
        gate.withLock { received[lease.lowercased()] ?? [] }
    }

    func send(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        guard let status else { throw URLError(.cannotConnectToHost) }
        let path = request.url!.path
        if path.hasSuffix("/log") {
            let body = String(decoding: request.httpBody ?? Data(), as: UTF8.self)
            let lease = path.split(separator: "/").dropLast().last.map(String.init)!.lowercased()
            gate.withLock {
                requests.append(body)
                if status == 200, let object = try? JSONSerialization.jsonObject(with: Data(body.utf8)) as? [String: Any],
                   let lines = object["lines"] as? [[String: Any]] {
                    received[lease, default: []].append(contentsOf: lines)
                }
            }
        }
        let data = try JSONSerialization.data(withJSONObject: reply)
        return (data, HTTPURLResponse(url: request.url!, statusCode: status, httpVersion: nil, headerFields: nil)!)
    }

    func download(_ request: URLRequest, to destination: URL) async throws -> HTTPURLResponse {
        throw URLError(.unsupportedURL)
    }

    func upload(_ request: URLRequest, fromFile file: URL) async throws -> (Data, HTTPURLResponse) {
        try await send(request)
    }
}

@Suite("This Mac's part of a job's log")
struct JobLogSpoolTests {
    private let root = FileManager.default.temporaryDirectory.appendingPathComponent("optimisarr-worker-log-\(UUID().uuidString)")
    private let pairing = StoredPairing(serverAddress: "https://server.example.com", credential: "a-worker-credential", workerId: 7)
    private var folder: URL { root.appendingPathComponent("JobLogs", isDirectory: true) }

    private func files() -> [String] {
        ((try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? []).sorted()
    }

    private func client(_ server: LogServer, level: String? = "Normal") -> SidecarClient {
        let client = SidecarClient(transport: server, log: JobLogSpool(directory: folder))
        client.log.serverWants(level)
        return client
    }

    private func send(_ client: SidecarClient) async {
        await client.sendLog(serverAddress: pairing.serverAddress, credential: pairing.credential, limit: 10)
    }

    @Test("lines reach the server in order, and the file goes once it has them all")
    func inOrder() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let server = LogServer()
        let client = client(server)
        let lease = UUID().uuidString
        let writer = client.log.open(leaseId: lease, credential: pairing.credential)
        await JobLog.recording(to: writer) {
            JobLog.say("encode", "First")
            await send(client)
            JobLog.say("encode", "Second", level: .warning)
        }
        writer.close()
        #expect(files().count == 1)
        await send(client)

        let lines = server.lines(lease)
        #expect(lines.map { $0["sequence"] as? Int } == [1, 2])
        #expect(lines.map { $0["text"] as? String } == ["First", "Second"])
        #expect(lines.map { $0["level"] as? String } == ["Info", "Warning"])
        #expect(lines.map { $0["code"] as? String } == ["worker.encode", "worker.encode"])
        #expect(files().isEmpty)
    }

    @Test("lines wait out a lost connection and a restart")
    func lostConnection() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let server = LogServer()
        server.status = nil
        let before = client(server)
        let lease = UUID().uuidString
        let writer = before.log.open(leaseId: lease, credential: pairing.credential)
        await JobLog.recording(to: writer) { JobLog.say("encode", "Written while the server was away") }
        writer.close()
        await send(before)

        server.status = 200
        await send(client(server))

        #expect(server.lines(lease).map { $0["text"] as? String } == ["Written while the server was away"])
        #expect(files().isEmpty)
    }

    @Test("lines are kept only while the server might still take them",
          arguments: [(503, 1), (401, 1), (404, 0), (410, 0), (400, 0)])
    func keptWhileUseful(status: Int, kept: Int) async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let server = LogServer()
        server.status = status
        let client = client(server)
        let writer = client.log.open(leaseId: UUID().uuidString, credential: pairing.credential)
        await JobLog.recording(to: writer) { JobLog.say("encode", "x") }
        writer.close()
        await send(client)

        #expect(files().count == kept)
        #expect(server.requests.count == 1)
    }

    @Test("an older server that names no level is sent nothing")
    func olderServer() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let server = LogServer()
        let client = client(server, level: nil)
        let writer = client.log.open(leaseId: UUID().uuidString, credential: pairing.credential)
        await JobLog.recording(to: writer) { JobLog.say("encode", "x") }
        writer.close()
        await send(client)

        #expect(server.requests.isEmpty)
        #expect(!FileManager.default.fileExists(atPath: folder.path))
    }

    @Test("a command is shown when it fails, or when the level is verbose")
    func commands() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let server = LogServer()
        let client = client(server)
        let lease = UUID().uuidString
        let shell = URL(fileURLWithPath: "/bin/sh")
        let writer = client.log.open(leaseId: lease, credential: pairing.credential)
        await JobLog.recording(to: writer) {
            _ = await ProcessCommandRunner().run(shell, ["-c", "echo quiet"])
            _ = await ProcessCommandRunner().run(shell, ["-c", "echo broken >&2; exit 3"])
            client.log.serverWants("Verbose")
            _ = try? await ProcessTranscodeRunner().run(shell, ["-c", "echo loud >&2"]) { _ in }
        }
        writer.close()
        await send(client)

        let lines = server.lines(lease)
        let texts = lines.compactMap { $0["text"] as? String }
        #expect(!texts.contains { $0.contains("quiet") })
        #expect(texts.contains("sh -c 'echo broken >&2; exit 3'"))
        #expect(texts.contains { $0.hasPrefix("sh exited with code 3") })
        #expect(texts.contains("broken"))
        #expect(texts.contains("loud"))
        #expect((lines.first?["values"] as? [String: String]).map { Set($0.keys) } == ["tool", "run"])
    }

    @Test("the credential never reaches the file or the server")
    func credential() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let server = LogServer()
        let client = client(server)
        let writer = client.log.open(leaseId: UUID().uuidString, credential: pairing.credential)
        await JobLog.recording(to: writer) { JobLog.say("encode", "Sent with \(pairing.credential) and Bearer abcdefghijkl") }
        let written = try String(contentsOf: folder.appendingPathComponent(try #require(files().first)), encoding: .utf8)
        #expect(!written.contains(pairing.credential))
        #expect(!written.contains("abcdefghijkl"))
        writer.close()
        await send(client)

        #expect(!(server.requests.first ?? "").contains(pairing.credential))
    }

    @Test("one claim's log is bounded and keeps room for its steps")
    func bounded() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let server = LogServer()
        let limit: Int64 = 40_000
        let batchBytes = 4_000
        let client = SidecarClient(transport: server, log: JobLogSpool(directory: folder, maximumBytes: limit, reservedForSteps: 8_000, bytesPerBatch: batchBytes))
        client.log.serverWants("Verbose")
        let lease = UUID().uuidString
        let writer = client.log.open(leaseId: lease, credential: pairing.credential)
        let chunk = String(repeating: "x", count: 1_000)
        for _ in 0..<50 { writer.write(.info, .output, "tool.output", chunk) }
        await JobLog.recording(to: writer) { JobLog.say("encode", "Still recorded") }
        let size = try FileManager.default.attributesOfItem(atPath: folder.appendingPathComponent(try #require(files().first)).path)[.size] as? NSNumber
        #expect((size?.int64Value ?? .max) < limit)
        writer.close()
        await client.sendLog(serverAddress: pairing.serverAddress, credential: pairing.credential, limit: 10)

        let lines = server.lines(lease)
        #expect(lines.filter { $0["code"] as? String == "worker.detailStopped" }.count == 1)
        #expect(lines.last?["text"] as? String == "Still recorded")
        #expect(server.requests.count > 1)
        #expect(server.requests.allSatisfy { $0.utf8.count < batchBytes * 2 })
        #expect(files().isEmpty)
    }

    @Test("a line cut short by a crash is left out")
    func tornLine() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let lease = UUID().uuidString.lowercased()
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try Data("{\"sequence\":1,\"text\":\"whole\"}\n{\"sequence\":2,\"te".utf8).write(to: folder.appendingPathComponent("\(lease).jsonl"))
        let server = LogServer()
        await send(client(server))

        #expect(server.lines(lease).map { $0["text"] as? String } == ["whole"])
        #expect(files().isEmpty)
    }

    @Test("a corrupt line is skipped without losing valid lines in the same batch")
    func corruptLineSkipped() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let lease = UUID().uuidString.lowercased()
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try Data("{\"sequence\":1,\"text\":\"first\"}\n{\"sequence\":2,\"broken\n{\"sequence\":3,\"text\":\"last\"}\n".utf8)
            .write(to: folder.appendingPathComponent("\(lease).jsonl"))
        let server = LogServer()
        await send(client(server))

        #expect(server.lines(lease).map { $0["text"] as? String } == ["first", "last"])
        #expect(files().isEmpty)
    }

    @Test("long output keeps both start and end, and Basic Instinct is not altered")
    func truncationAndBasicInstinct() {
        let input = "BANNER_START " + String(repeating: "x", count: 25_000) + " TAIL_ERROR_REASON"
        let truncated = JobLogSpool.truncateKeepingEnds(input, maxLength: 16 * 1024)
        #expect(truncated.contains("BANNER_START"))
        #expect(truncated.contains("TAIL_ERROR_REASON"))

        let filter = LogSecretFilter(known: [])
        #expect(filter.clean("Queued Basic Instinct (1992).mkv") == "Queued Basic Instinct (1992).mkv")
        let auth = filter.clean("Authorization: Basic dXNlcjpwYXNz")
        #expect(!auth.contains("dXNlcjpwYXNz"))
        #expect(auth.contains(LogSecretFilter.replacement))
    }

    @Test("verbose tool output streams live before the command finishes")
    func liveVerboseStreaming() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let server = LogServer()
        let client = client(server, level: "Verbose")
        let lease = UUID().uuidString
        let writer = client.log.open(leaseId: lease, credential: pairing.credential)
        await JobLog.recording(to: writer) {
            let record = ToolRunRecord.begin(URL(fileURLWithPath: "/usr/bin/ffmpeg"), ["-i", "in.mkv"])
            // Emit 45 non-progress lines + 1 progress line without calling completed() yet.
            let lines = (1...45).map { "line-\($0)" }.joined(separator: "\n") + "\nframe= 12 fps= 30.0 size= 100kB time=00:00:01.00 speed=2.0x\n"
            record?.appendOutput(Data(lines.utf8))
            await send(client)
            let midRun = server.lines(lease).compactMap { $0["text"] as? String }
            #expect(midRun.contains { $0.contains("line-1") && $0.contains("line-40") })
            #expect(!midRun.contains { $0.contains("frame= 12") })
            record?.completed(0, output: nil)
        }
        writer.close()
        await send(client)

        let all = server.lines(lease).compactMap { $0["text"] as? String }
        #expect(all.contains { $0.contains("line-45") })
        #expect(all.contains { $0.hasPrefix("ffmpeg finished in ") })
    }

    @Test("what an earlier run left is dropped after a day, and other files are left alone")
    func leftovers() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let old = folder.appendingPathComponent("\(UUID().uuidString.lowercased()).jsonl")
        try Data("{\"sequence\":1}\n".utf8).write(to: old)
        try FileManager.default.setAttributes([.modificationDate: Date().addingTimeInterval(-25 * 3600)], ofItemAtPath: old.path)
        try Data("mine".utf8).write(to: folder.appendingPathComponent("notes.jsonl"))
        let server = LogServer()
        await send(client(server))

        #expect(files() == ["notes.jsonl"])
        #expect(server.requests.isEmpty)
    }

    @Test("a folder that cannot be written costs the log and nothing else")
    func unwritable() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        try Data("a file where the folder should be".utf8).write(to: folder)
        let server = LogServer()
        let client = client(server)
        let writer = client.log.open(leaseId: UUID().uuidString, credential: pairing.credential)
        await JobLog.recording(to: writer) { JobLog.say("encode", "x") }
        writer.close()
        await send(client)

        #expect(server.requests.isEmpty)
    }

    @Test("the level comes from the check-in and changes with a renewal")
    func level() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let server = LogServer()
        let client = client(server, level: nil)
        server.reply = ["workerId": 7, "protocolVersion": 17, "heartbeatIntervalSeconds": 30, "logLevel": "Normal"]
        _ = try await client.heartbeat(serverAddress: pairing.serverAddress, credential: pairing.credential, freeScratchBytes: 1, maxConcurrency: 1)
        #expect(client.log.wanted)
        #expect(!client.log.verbose)

        server.reply = ["leaseId": UUID().uuidString, "logLevel": "Verbose"]
        try await client.renew(serverAddress: pairing.serverAddress, credential: pairing.credential, leaseId: UUID().uuidString)
        #expect(client.log.verbose)
    }

    @Test("pairing again forgets lines meant for the previous server")
    func pairingClears() async throws {
        defer { try? FileManager.default.removeItem(at: root) }
        let server = LogServer()
        let client = client(server)
        let writer = client.log.open(leaseId: UUID().uuidString, credential: pairing.credential)
        await JobLog.recording(to: writer) { JobLog.say("encode", "x") }
        writer.close()
        server.reply = ["workerId": 8, "credential": "a-new-credential", "protocolVersion": 17]
        _ = try await client.pair(serverAddress: pairing.serverAddress, pin: "12345678",
                                  capabilities: SidecarCapabilities.provenToday(name: "Test Mac"))

        #expect(files().isEmpty)
    }
}
