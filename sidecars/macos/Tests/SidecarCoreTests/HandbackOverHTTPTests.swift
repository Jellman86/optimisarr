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
}
