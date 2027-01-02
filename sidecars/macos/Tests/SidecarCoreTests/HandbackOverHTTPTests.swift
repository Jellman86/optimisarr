import CryptoKit
import Foundation
import Testing
@testable import SidecarCore

private let original = Data(repeating: 7, count: 64)
private let lease = "8b1e2c3d-0000-4000-8000-000000000001"

private func work(at root: URL) -> URL { root.appendingPathComponent("work", isDirectory: true) }

private func temporaryFolder() -> URL {
    FileManager.default.temporaryDirectory.appendingPathComponent("optimisarr-handback-\(UUID().uuidString)")
}

private func videoJob() -> Assignment {
    Assignment(leaseId: lease, jobId: 12, sourceBytes: Int64(original.count), videoEncoder: "libx265", renewWithinSeconds: 30,
        arguments: ["-i", "{{input}}", "-c:v:0", "libx265", "{{output}}.mp4"], outputExtension: "mp4",
        quality: QualityRequirement(measure: false, model: "vmaf_v0.6.1", frameSubsample: 1, clipVmaf: false,
            minimumHarmonicMean: 0, minimumMinimum: 0))
}

/// An encoder that runs until it is stopped.
private func slowEncoder(in root: URL) throws -> URL {
    try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    let script = root.appendingPathComponent("encoder")
    try Data("#!/bin/sh\nexec /bin/sleep 30\n".utf8).write(to: script)
    try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: script.path)
    return script
}

/// The original, as the server sends it in one piece.
private let originalReply = LoopbackServer.Reply(status: 200, type: "application/octet-stream",
    headers: ["X-Optimisarr-Source-Sha256": SHA256.hash(data: original).map { String(format: "%02x", $0) }.joined()], body: original)

@Suite("What a job does over real HTTP when the server is away or the job is gone", .timeLimit(.minutes(1)))
struct JobOverHTTPTests {
    private func runner(_ root: URL, ffmpeg: URL = URL(fileURLWithPath: "/usr/bin/true"),
                        transcoder: any TranscodeRunner = FakeTranscodeRunner(), leaseLifetime: TimeInterval = 300,
                        hash: (@Sendable (URL) throws -> String)? = nil) -> JobRunner {
        JobRunner(client: SidecarClient(log: JobLogSpool(directory: nil)), ffmpeg: ffmpeg,
            runner: transcoder, scratchRoot: work(at: root), nativeTools: nil, leaseLifetime: leaseLifetime, hash: hash,
            sleep: { _ in try await Task.sleep(nanoseconds: 50_000_000) })
    }

    private func pairing(_ server: LoopbackServer) -> StoredPairing {
        StoredPairing(serverAddress: server.address, credential: "fixture", workerId: 3)
    }

    @Test("a proxy's not-found page where the upload should carry on does not send the whole file instead")
    func proxyPageKeepsTheUploadResumable() async throws {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        // The server already holds the first five bytes of fifteen.
        let server = try await LoopbackServer { asked, before in
            if asked.hasSuffix("/source") { return originalReply }
            if asked.hasSuffix("/result/offset") { return before < 2 ? .proxyPage(404) : .json(200, #"{"bytes":5}"#) }
            if asked.hasPrefix("PATCH") { return .json(200, #"{"bytes":15}"#) }
            if asked.hasSuffix("/result") || asked.hasSuffix("/result/complete") {
                return .json(202, #"{"jobId":12,"bytes":15,"candidateSha256":"x"}"#)
            }
            return .noContent
        }
        defer { server.stop() }

        let outcome = await runner(root).execute(videoJob(), pairing: pairing(server)) { _ in }

        #expect(outcome == .delivered(jobId: 12, bytes: 15))
        #expect(!server.requests.contains("POST /api/workers/leases/\(lease)/result"))
        #expect(server.count("/result/offset") == 3)
    }

    @Test("a finished file is not sent for a job the server has removed")
    func removedJobIsNotSentTo() async throws {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let server = try await LoopbackServer { asked, _ in
            if asked.hasSuffix("/source") { return originalReply }
            return asked.contains("/result") ? .leaseRemoved : .noContent
        }
        defer { server.stop() }

        let outcome = await runner(root).execute(videoJob(), pairing: pairing(server)) { _ in }

        guard case .leaseLost = outcome else { Issue.record("expected the job to be over, got \(outcome)"); return }
        #expect(!server.requests.contains("POST /api/workers/leases/\(lease)/result"))
        #expect(server.count("/result/offset") == 1)
    }

    /// A server that answers as `answer` says and otherwise takes the upload in one part.
    private func uploadServer(_ answer: @escaping @Sendable (String, Int) -> LoopbackServer.Reply?) async throws -> LoopbackServer {
        try await LoopbackServer { asked, before in
            if let reply = answer(asked, before) { return reply }
            if asked.hasSuffix("/source") { return originalReply }
            if asked.hasSuffix("/result/offset") { return .json(200, #"{"bytes":0}"#) }
            if asked.hasPrefix("PATCH") { return .json(200, #"{"bytes":15}"#) }
            return asked.hasSuffix("/complete") ? .json(202, #"{"jobId":12,"bytes":15,"candidateSha256":"x"}"#) : .noContent
        }
    }

    @Test("an upload that lost its place carries on from what the server holds")
    func uploadThatLostItsPlace() async throws {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        // A restart cuts the first part off after five bytes, and the server is still away when asked how many it has.
        let server = try await uploadServer { asked, before in
            if asked.hasSuffix("/result/offset"), before > 0 { return before == 1 ? .proxyPage(502) : .json(200, #"{"bytes":5}"#) }
            guard asked.hasPrefix("PATCH"), before < 2 else { return nil }
            return before == 0 ? .proxyPage(502) : .conflict("worker.result.offsetMismatch", args: #"{"bytes":5}"#)
        }
        defer { server.stop() }

        let outcome = await runner(root).execute(videoJob(), pairing: pairing(server)) { _ in }

        #expect(outcome == .delivered(jobId: 12, bytes: 15))
        #expect(server.count("/result") == 3)
    }

    @Test("a file the server is busy with is waited for, and the finished encode is kept", arguments: ["/result", "/result/complete"])
    func busyFileIsWaitedFor(call: String) async throws {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let server = try await uploadServer { asked, before in
            asked.hasSuffix(call) && before < 3 ? .conflict("dedupe.reserved") : nil
        }
        defer { server.stop() }

        let outcome = await runner(root).execute(videoJob(), pairing: pairing(server)) { _ in }

        #expect(outcome == .delivered(jobId: 12, bytes: 15))
        #expect(server.count(call) == 4)
    }

    @Test("a file the server never lets go of is not waited for without end", arguments: ["/result", "/result/complete"])
    func busyFileIsGivenUp(call: String) async throws {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let server = try await uploadServer { asked, _ in asked.hasSuffix(call) ? .conflict("dedupe.reserved") : nil }
        defer { server.stop() }

        let outcome = await runner(root).execute(videoJob(), pairing: pairing(server)) { _ in }

        guard case .released = outcome else { Issue.record("expected the job to be handed back, got \(outcome)"); return }
        #expect((2...JobRunner.maxChunkFailures + 1).contains(server.count(call)))
        #expect(server.count("/release") == 1)
    }

    @Test("a refusal that waiting cannot change hands the job back at once", arguments: [
        ("/result/offset", "worker.result.uploadChanged"), ("/result", "worker.result.budgetUnavailable"),
        ("/result", "worker.result.evidenceMissing"), ("/result", "worker.result.attemptEnded"),
        ("/result", "worker.result.jobNotLeased"), ("/result/complete", "worker.result.uploadChanged")])
    func finalRefusalHandsBack(call: String, code: String) async throws {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let server = try await uploadServer { asked, _ in asked.hasSuffix(call) ? .conflict(code) : nil }
        defer { server.stop() }

        let outcome = await runner(root).execute(videoJob(), pairing: pairing(server)) { _ in }

        #expect(outcome == .released(jobId: 12, reason: "The server's own reason."))
        #expect(server.count(call) == 1)
        #expect(server.count("/release") == 1)
    }

    @Test("a server that refuses the same place again and again ends the delivery",
          arguments: ["worker.result.offsetMismatch", "worker.result.uploadChanged"])
    func samePlaceRefused(code: String) async throws {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        // What a server that lost the part it held says for good. Each try sends up to 64 MB.
        let server = try await uploadServer { asked, _ in asked.hasPrefix("PATCH") ? .conflict(code, args: #"{"bytes":0}"#) : nil }
        defer { server.stop() }

        let outcome = await runner(root).execute(videoJob(), pairing: pairing(server)) { _ in }

        guard case .released = outcome else { Issue.record("expected the job to be handed back, got \(outcome)"); return }
        #expect((2...5).contains(server.count("/result")))
        #expect(server.count("/release") == 1)
    }

    @Test("one clock covers every stage, so a job ends once the server has been away for as long as it holds one")
    func stagesShareOneClock() async throws {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        // Renewals never arrive. No stage is as long as the lease, but together they are twice as long.
        let server = try await LoopbackServer { asked, _ in
            if asked.hasSuffix("/source") { return originalReply }
            if asked.hasSuffix("/renew") { return .proxyPage(502) }
            if asked.hasSuffix("/result/offset") { return .json(200, #"{"bytes":15}"#) }
            return asked.hasSuffix("/complete") ? .json(202, #"{"jobId":12,"bytes":15,"candidateSha256":"x"}"#) : .noContent
        }
        defer { server.stop() }
        let read = FilesRead()

        let outcome = await runner(root, transcoder: FakeTranscodeRunner(delay: 1), leaseLifetime: 1.5) { file in
            read.add(file)
            Thread.sleep(forTimeInterval: 1)
            return try JobRunner.sha256(of: file)
        }.execute(videoJob(), pairing: pairing(server)) { _ in }

        #expect(server.count("/renew") > 0, "the test proves nothing if no renewal was attempted")
        guard case .leaseLost = outcome else { Issue.record("expected the lease to be over, got \(outcome)"); return }
        #expect(read.names == ["source"])
        #expect(server.count("/complete") == 0)
    }

    @Test("a hand-back waits only for what is left of the lease")
    func handBackSharesTheClock() async throws {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let server = try await LoopbackServer { asked, _ in asked.hasSuffix("/source") ? originalReply : .proxyPage(502) }
        defer { server.stop() }

        let started = Date()
        let outcome = await runner(root, transcoder: FakeTranscodeRunner(exitCode: 1, delay: 3), leaseLifetime: 4)
            .execute(videoJob(), pairing: pairing(server)) { _ in }

        guard case .leaseLost = outcome else { Issue.record("expected the lease to be over, got \(outcome)"); return }
        #expect(server.count("/release") > 0)
        #expect(Date().timeIntervalSince(started) < 6.5)
    }

    @Test("stopping a job hands it back at once, and not as a failure of its file")
    func stoppingReachesTheServer() async throws {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let server = try await LoopbackServer { asked, _ in asked.hasSuffix("/source") ? originalReply : .noContent }
        defer { server.stop() }
        // A real process, because one that is stopped ends with an exit code like one that failed.
        let encoder = try slowEncoder(in: root)
        let job = Task { [runner = runner(root, ffmpeg: encoder, transcoder: ProcessTranscodeRunner()), pairing = pairing(server)] in
            await runner.execute(videoJob(), pairing: pairing) { _ in }
        }
        try await waitFor(timeout: 20, "the encode to begin") { server.count("/renew") > 0 }

        job.cancel()
        let outcome = await job.value

        guard case .released = outcome else { Issue.record("expected an acknowledged hand-back, got \(outcome)"); return }
        #expect(server.count("/interrupted") == 1)
        #expect(server.count("/release") == 0)
    }

    @Test("stopping does not wait long for a server that accepts the hand-back and never answers")
    func stoppingIsBounded() async throws {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let server = try await LoopbackServer { asked, _ in
            if asked.hasSuffix("/source") { return originalReply }
            return asked.hasSuffix("/interrupted") ? nil : .noContent
        }
        defer { server.stop() }
        let job = Task { [runner = runner(root, transcoder: FakeTranscodeRunner(delay: 30)), pairing = pairing(server)] in
            await runner.execute(videoJob(), pairing: pairing) { _ in }
        }
        try await waitFor(timeout: 20, "the encode to begin") { server.count("/renew") > 0 }

        let stopped = Date()
        job.cancel()
        let outcome = await job.value

        guard case .unconfirmed = outcome else { Issue.record("expected the hand-back to stay unconfirmed, got \(outcome)"); return }
        #expect(server.count("/interrupted") == 1)
        #expect(Date().timeIntervalSince(stopped) < 12)
    }
}

@Suite("Which answers end a log, over real HTTP", .timeLimit(.minutes(1)))
struct LogAnswersOverHTTPTests {
    private func sentWith(_ reply: LoopbackServer.Reply) async throws -> (jobLinesKept: Bool, deviceLogWanted: Bool) {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let server = try await LoopbackServer { _, _ in reply }
        defer { server.stop() }
        let client = SidecarClient(log: JobLogSpool(directory: root.appendingPathComponent("JobLogs")),
            deviceLog: DeviceLogSpool(directory: root.appendingPathComponent("DeviceLogs")))
        client.log.serverWants("Normal")
        client.deviceLog.serverWants("Normal")
        let writer = client.log.open(leaseId: lease, credential: "fixture")
        await JobLog.recording(to: writer) { JobLog.say("encode", "x") }
        writer.close()
        client.deviceLog.write(level: .info, category: "session", code: "sidecar.status", text: "Connected")

        await client.sendLog(serverAddress: server.address, credential: "fixture", limit: 10)
        await client.sendDeviceLog(serverAddress: server.address, credential: "fixture", limit: 10)

        #expect(server.count("/leases/\(lease)/log") == 1 && server.count("/workers/log") == 1)
        return (client.log.next(leaseId: nil) != nil, client.deviceLog.wanted)
    }

    @Test("a proxy's own page costs no log line and does not stop this Mac's log", arguments: [404, 405, 502])
    func proxyPage(status: Int) async throws {
        let result = try await sentWith(.proxyPage(status))
        #expect(result.jobLinesKept)
        #expect(result.deviceLogWanted)
    }

    @Test("lines for a job the server has removed are dropped")
    func removedJob() async throws {
        let result = try await sentWith(.leaseRemoved)
        #expect(!result.jobLinesKept)
        #expect(result.deviceLogWanted)
    }
}

@MainActor
@Suite("A session's hand-backs over real HTTP", .timeLimit(.minutes(1)))
struct SessionOverHTTPTests {
    nonisolated private static let beat = LoopbackServer.Reply.json(200, #"{"workerId":4,"protocolVersion":19,"heartbeatIntervalSeconds":30}"#)
    nonisolated private static let claimed = LoopbackServer.Reply.json(200, #"""
        {"leaseId":"\#(lease)","jobId":12,"sourceBytes":64,"videoEncoder":"libx265","renewWithinSeconds":30,
         "arguments":["-i","{{input}}","-c:v:0","libx265","{{output}}.mp4"],"outputExtension":"mp4",
         "quality":{"measure":false,"model":"vmaf_v0.6.1","frameSubsample":1,"clipVmaf":false,"minimumHarmonicMean":0,"minimumMinimum":0}}
        """#)

    private func session(_ server: LoopbackServer, concurrency: Int, executor: (SidecarClient) -> any WorkExecutor) -> SidecarSession {
        let client = SidecarClient(log: JobLogSpool(directory: nil), deviceLog: DeviceLogSpool(directory: nil))
        return SidecarSession(client: client,
            store: InMemoryCredentialStore(stored: StoredPairing(serverAddress: server.address, credential: "fixture", workerId: 4)),
            capabilities: SidecarCapabilities(name: "Fixture", videoEncoders: ["libx265"], maxConcurrency: concurrency), prober: nil,
            executor: executor(client), jobConcurrency: concurrency, persistConcurrency: { _ in },
            sleep: { _ in try await Task.sleep(nanoseconds: 20_000_000) })
    }

    @Test("a job in flight when the Mac sleeps goes back to the server, and the Mac takes work again when it wakes")
    func sleepAndWake() async throws {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let server = try await LoopbackServer { asked, before in
            if asked.hasSuffix("/heartbeat") { return Self.beat }
            if asked.hasSuffix("/claim"), before == 0 { return Self.claimed }
            return asked.hasSuffix("/source") ? originalReply : .noContent
        }
        defer { server.stop() }
        let encoder = try slowEncoder(in: root)
        let session = session(server, concurrency: 1) {
            JobRunner(client: $0, ffmpeg: encoder, scratchRoot: work(at: root), nativeTools: nil,
                sleep: { _ in try await Task.sleep(nanoseconds: 50_000_000) })
        }
        session.restore()
        defer { session.unpair() }
        try await waitFor(timeout: 20, "the job to be running") { server.count("/renew") > 0 }

        await session.systemWillSleep()

        let claims = server.count("/claim")
        #expect(server.count("/interrupted") == 1)
        if case let .released(12, reason) = session.lastOutcome { #expect(reason.contains("went to sleep")) }
        else { Issue.record("expected an acknowledged hand-back, got \(String(describing: session.lastOutcome))") }
        session.systemDidWake()
        try await waitFor(timeout: 20, "another claim after waking") { server.count("/claim") > claims }
    }

    @Test("a hand-back the old server never answered does not hold off jobs from a server paired afterwards")
    func pairedWithAnotherServer() async throws {
        let root = temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let old = try await LoopbackServer { asked, _ in
            if asked.hasSuffix("/heartbeat") { return Self.beat }
            if asked.hasSuffix("/claim") { return Self.claimed }
            if asked.hasSuffix("/interrupted") { return .proxyPage(502) }
            return asked.hasSuffix("/source") ? originalReply : .noContent
        }
        defer { old.stop() }
        let new = try await LoopbackServer { asked, _ in
            if asked.hasSuffix("/pair") { return .json(200, #"{"workerId":9,"credential":"another","protocolVersion":19}"#) }
            return asked.hasSuffix("/heartbeat") ? Self.beat : .noContent
        }
        defer { new.stop() }
        let encoder = try slowEncoder(in: root)
        let session = session(old, concurrency: 1) {
            JobRunner(client: $0, ffmpeg: encoder, scratchRoot: work(at: root), nativeTools: nil,
                sleep: { _ in try await Task.sleep(nanoseconds: 50_000_000) })
        }
        session.restore()
        defer { session.unpair() }
        try await waitFor(timeout: 20, "the job to be running") { old.count("/renew") > 0 }

        session.unpair()
        await session.pair(serverAddress: new.address, pin: "123456")
        try await waitFor(timeout: 20, "the old server's hand-back to fail") {
            if case .unconfirmed = session.lastOutcome { true } else { false }
        }
        let claims = new.count("/claim")
        try await waitFor(timeout: 20, "the new server to be asked for work") { new.count("/claim") > claims }
    }

    @Test("a job offered again that cannot be handed back holds off new work, unless the server says its lease has ended",
          arguments: [(502, true), (409, false)])
    func jobOfferedAgain(status: Int, unconfirmed: Bool) async throws {
        // The server gave up on a Mac it had not heard from, then offered the job to the same Mac.
        let server = try await LoopbackServer { asked, before in
            if asked.hasSuffix("/heartbeat") { return Self.beat }
            if asked.hasSuffix("/claim") { return before < 2 ? Self.claimed : .noContent }
            return asked.hasSuffix("/interrupted") ? .proxyPage(status) : .noContent
        }
        defer { server.stop() }
        let executor = HangingExecutor()
        let session = session(server, concurrency: 2) { _ in executor }
        session.restore()
        defer { session.unpair() }
        try await waitFor(timeout: 20, "the second offer to be handed back") { server.count("/interrupted") > 0 }
        let beats = server.count("/heartbeat")
        try await waitFor(timeout: 20, "more check-ins") { server.count("/heartbeat") >= beats + 4 }

        #expect(executor.startedCount == 1 && !executor.cancelled)
        #expect((server.count("/claim") == 2) == unconfirmed)
        if unconfirmed {
            guard case .unconfirmed(12, _) = session.lastOutcome else {
                Issue.record("expected an unconfirmed hand-back, got \(String(describing: session.lastOutcome))"); return
            }
        }
    }
}
