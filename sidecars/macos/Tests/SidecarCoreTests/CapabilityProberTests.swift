import Foundation
import Testing
@testable import SidecarCore

/// Answers scripted per command, so the two-stage probe can be walked without a real ffmpeg.
final class ScriptedRunner: CommandRunner, @unchecked Sendable {
    private let lock = NSLock()
    private var replies: [String: (Int32, String)]
    private(set) var probedEncoders: [String] = []

    init(_ replies: [String: (Int32, String)]) { self.replies = replies }

    private static func unescapeFilterOptionPath(_ escaped: String) -> String {
        // Mirror FFmpeg's two av_get_token unescaping passes so the scripted runner writes to
        // the same concrete path FFmpeg opens when a test uses an unusual scratch directory.
        func unescapeOnce(_ input: String) -> String {
            var output = String()
            var index = input.startIndex
            while index < input.endIndex {
                let ch = input[index]
                if ch == "\\" {
                    let next = input.index(after: index)
                    if next < input.endIndex {
                        output.append(input[next])
                        index = input.index(after: next)
                        continue
                    }
                }
                output.append(ch)
                index = input.index(after: index)
            }
            return output
        }
        return unescapeOnce(unescapeOnce(escaped))
    }

    private(set) var vmafFilterGraphs: [String] = []

    func run(_ executable: URL, _ arguments: [String]) async -> (exitCode: Int32, output: String) {
        lock.withLock {
            if arguments.contains("-encoders") { return replies["encoders"] ?? (1, "") }
            if arguments.contains("-filters") { return replies["filters"] ?? (1, "") }
            if let index = arguments.firstIndex(of: "-lavfi"), index + 1 < arguments.count {
                let graph = arguments[index + 1]
                vmafFilterGraphs.append(graph)
                let model = graph.contains("vmaf_v1.0.16_1d5h_2160") ? "vmaf_v1.0.16_1d5h_2160" : "vmaf_v1.0.16_3d0h"
                let response = replies[model] ?? (0, "")
                if let start = graph.range(of: "log_path="), let end = graph[start.upperBound...].range(of: ":shortest=") {
                    let path = Self.unescapeFilterOptionPath(String(graph[start.upperBound..<end.lowerBound]))
                    try? (response.1 == "no scores" ? "{}" : "{\"version\":\"\(response.1 == "old library" ? "3.2.0" : "3.2.1")\",\"frames\":[{\"metrics\":{\"vmaf\":100}}]}").write(toFile: path, atomically: true, encoding: .utf8)
                }
                return response
            }
            if arguments.contains("-hwaccels") { return replies["hwaccels"] ?? (1, "") }
            // The decode half of the hardware round trip.
            if arguments.contains("-hwaccel") { return replies["decode"] ?? (1, "") }
            // A confirmation encode, video or audio; remember which encoder was proved.
            for flag in ["-c:v", "-c:a"] {
                if let index = arguments.firstIndex(of: flag), index + 1 < arguments.count {
                    let encoder = arguments[index + 1]
                    probedEncoders.append(encoder)
                    return replies[encoder] ?? (0, "")
                }
            }
            return (1, "")
        }
    }
}

private let listing = """
 V....D hevc_videotoolbox    VideoToolbox H.265 Encoder
 V....D libx265              libx265 H.265 / HEVC
"""

@Suite("Capability probing")
struct CapabilityProberTests {
    private func probe(_ runner: ScriptedRunner, name: String = "Mac", maxConcurrency: Int = 1) async -> SidecarCapabilities {
        let scratch = FileManager.default.temporaryDirectory
            .appendingPathComponent("optimisarr-captest-\(UUID().uuidString)", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: scratch) }
        return await CapabilityProber(
            ffmpeg: URL(fileURLWithPath: "/fake/ffmpeg"),
            runner: runner,
            scratchDirectory: scratch,
            native: nil
        ).probe(name: name, maxConcurrency: maxConcurrency)
    }

    @Test("claims nothing at all when there is no ffmpeg to ask")
    func noFfmpeg() async {
        // The state this app ships in today. Nothing proved means the server's fail-closed matcher
        // never offers it work, which is correct rather than a limitation to work around.
        let capabilities = await CapabilityProber(ffmpeg: nil).probe(name: "Bare")

        #expect(capabilities.videoEncoders.isEmpty)
        #expect(capabilities.vmaf == .none)
        #expect(capabilities.maxConcurrency == 0)
    }

    @Test("proves a VideoToolbox encoder with a real encode before advertising it")
    func confirmsHardware() async {
        let runner = ScriptedRunner([
            "encoders": (0, listing),
            "filters": (0, "libvmaf"),
            "hevc_videotoolbox": (0, ""),
        ])

        let capabilities = await probe(runner, name: "Mac", maxConcurrency: 2)

        #expect(capabilities.videoEncoders.contains("hevc_videotoolbox"))
        #expect(runner.probedEncoders.contains("hevc_videotoolbox"))
        // CPU encoders get the same treatment: proved by an encode, not trusted from the listing.
        #expect(runner.probedEncoders.contains("libx265"))
        #expect(capabilities.videoEncoders.contains("libx265"))
    }

    @Test("an audio encoder is proved before it is advertised")
    func provesAudioEncoders() async {
        // The bundled FFmpeg has aac and not libopus. Advertising libopus would earn this machine
        // a job whose command it cannot run, which it can only hand straight back.
        let runner = ScriptedRunner([
            "encoders": (0, listing + "\n A....D aac  AAC\n A....D libopus  libopus Opus"),
            "filters": (0, "libvmaf"),
            "hevc_videotoolbox": (0, ""),
            "aac": (0, ""),
            "libopus": (1, "Unknown encoder 'libopus'"),
        ])

        let capabilities = await probe(runner, name: "Mac")

        #expect(capabilities.audioEncoders.contains("aac"))
        #expect(!capabilities.audioEncoders.contains("libopus"))
    }

    @Test("a listed but crashing CPU encoder is not advertised")
    func rejectsBrokenSoftwareEncoder() async {
        // The bundled libx265 segfaulted on its first frame on 2026-09-13 while the sidecar still
        // advertised it, because CPU encoders were taken from the listing on trust. A crash is a
        // signal exit, not a clean non-zero status, and must count as a refusal just the same.
        let runner = ScriptedRunner([
            "encoders": (0, listing),
            "filters": (0, "libvmaf"),
            "hevc_videotoolbox": (0, ""),
            "libx265": (139, ""),
        ])

        let capabilities = await probe(runner, name: "Mac")

        #expect(!capabilities.videoEncoders.contains("libx265"))
        #expect(capabilities.videoEncoders.contains("hevc_videotoolbox"))
    }

    @Test("a listed but broken VideoToolbox encoder is not advertised")
    func rejectsBrokenHardware() async {
        // The reason listing alone is not enough: every Apple build lists VideoToolbox, and a job
        // scheduled against a capability that fails on first use can only fail.
        let runner = ScriptedRunner([
            "encoders": (0, listing),
            "filters": (0, "libvmaf"),
            "hevc_videotoolbox": (1, "Error opening encoder"),
        ])

        let capabilities = await probe(runner, name: "Mac")

        #expect(!capabilities.videoEncoders.contains("hevc_videotoolbox"))
        #expect(capabilities.videoEncoders.contains("libx265"))
    }

    @Test("reports CPU VMAF after both v1 models score pictures")
    func detectsVmaf() async {
        let runner = ScriptedRunner([
            "encoders": (0, listing), "filters": (0, "libvmaf"), "hevc_videotoolbox": (0, ""),
        ])

        #expect(await probe(runner, name: "Mac").vmaf == .cpu)
    }

    @Test("the v3.2.1 archive can report 3.2.0 in its score log")
    func acceptsUpstreamArchiveVersion() async {
        let runner = ScriptedRunner(["encoders": (0, listing), "filters": (0, "libvmaf"), "vmaf_v1.0.16_3d0h": (0, "old library")])
        #expect(await probe(runner, name: "Mac").vmaf == .cpu)
    }

    @Test("missing v1 model scores prevent VMAF advertisement", arguments: ["vmaf_v1.0.16_3d0h", "vmaf_v1.0.16_1d5h_2160"])
    func refusesUnprovedV1(model: String) async {
        let runner = ScriptedRunner(["encoders": (0, listing), "filters": (0, "libvmaf"), model: (0, "no scores")])
        #expect(await probe(runner, name: "Mac").vmaf == .none)
    }

    @Test("advertises no concurrency when it has no encoder to offer")
    func noEncodersMeansNoConcurrency() async {
        // Otherwise the server sees a live worker with capacity that it can never actually use.
        let runner = ScriptedRunner(["encoders": (0, " A....D aac  AAC"), "filters": (0, ""), "aac": (1, "Unavailable")])

        let capabilities = await probe(runner, name: "Mac", maxConcurrency: 4)

        #expect(capabilities.videoEncoders.isEmpty)
        #expect(capabilities.maxConcurrency == 0)
    }

    @Test("a failed listing is treated as no capability, not as an error to ignore")
    func failedListing() async {
        let runner = ScriptedRunner(["encoders": (1, "not found")])

        #expect(await probe(runner, name: "Mac").videoEncoders.isEmpty)
    }

    @Test("hardware decode is proved by a real round trip, not by the accelerator listing")
    func provesHardwareDecode() async {
        let runner = ScriptedRunner([
            "encoders": (0, listing), "filters": (0, "libvmaf"),
            "hevc_videotoolbox": (0, ""),
            "hwaccels": (0, "Hardware acceleration methods:\nvideotoolbox"),
            "decode": (0, ""),
        ])

        let capabilities = await probe(runner, name: "Mac")

        #expect(capabilities.hardwareDecoders.contains("videotoolbox"))
    }

    @Test("an accelerator that lists but cannot decode is not advertised")
    func rejectsBrokenDecode() async {
        // Same reasoning as the encoder: listing says ffmpeg was compiled for it, not that this
        // machine can open it.
        let runner = ScriptedRunner([
            "encoders": (0, listing), "filters": (0, "libvmaf"),
            "hevc_videotoolbox": (0, ""),
            "hwaccels": (0, "Hardware acceleration methods:\nvideotoolbox"),
            "decode": (1, "Failed to open decoder"),
        ])

        #expect(await probe(runner, name: "Mac").hardwareDecoders.isEmpty)
    }

    @Test("no hardware encoder means no hardware decode is claimed")
    func conservativeWithoutHardwareEncoder() async {
        // The round trip needs a hardware encoder to produce something to decode. Reporting decode
        // without having proved it would be a guess, and the conservative answer is silence.
        let runner = ScriptedRunner([
            "encoders": (0, " V....D libx265  libx265 H.265 / HEVC"),
            "filters": (0, "libvmaf"),
            "hwaccels": (0, "Hardware acceleration methods:\nvideotoolbox"),
        ])

        #expect(await probe(runner, name: "Mac").hardwareDecoders.isEmpty)
    }

    @Test("default capability probe scratch uses Application Support in production and isolates test runs from shared $TMPDIR")
    func isolatesDefaultScratchFromSharedTemp() async throws {
        let fakeSupport = URL(fileURLWithPath: "/Users/example/Library/Application Support", isDirectory: true)
        let fakeTemp = URL(fileURLWithPath: "/var/folders/example/T", isDirectory: true)
        let productionRoot = CapabilityProber.defaultScratchDirectory(
            isTestProcess: false, processIdentifier: 42, applicationSupport: fakeSupport, temporary: fakeTemp)
        #expect(productionRoot.standardizedFileURL.path == "/Users/example/Library/Application Support/OptimisarrSidecar/capability-probe")

        let fallbackRoot = CapabilityProber.defaultScratchDirectory(
            isTestProcess: false, processIdentifier: 42, applicationSupport: nil, temporary: fakeTemp)
        #expect(fallbackRoot.standardizedFileURL.path == "/var/folders/example/T/OptimisarrSidecar/capability-probe")

        let defaultScratch = CapabilityProber.defaultScratchDirectory()
        defer { try? FileManager.default.removeItem(at: defaultScratch) }
        let helper = RecordingCapabilityHelper()
        let native = NativeQualityCapabilityProber(tools: NativeQualityCapabilityTests.tools, helper: helper)
        let runner = ScriptedRunner(["encoders": (0, listing), "filters": (0, "libvmaf"), "hevc_videotoolbox": (0, "")])
        let prober = CapabilityProber(ffmpeg: NativeQualityCapabilityTests.tools.ffmpeg, runner: runner, native: native)

        _ = await prober.probe(name: "Mac")

        let probedRoot = try #require(helper.scratchRoot)
        let sharedTemp = FileManager.default.temporaryDirectory.standardizedFileURL.path
        let normalizedRoot = URL(fileURLWithPath: probedRoot).standardizedFileURL.path
        #expect(normalizedRoot == defaultScratch.standardizedFileURL.path)
        #expect(normalizedRoot != sharedTemp)
        #expect(normalizedRoot.hasPrefix(sharedTemp + "/"))
    }

    @Test("probing creates a missing dedicated scratch directory and still reports positive free space")
    func createsMissingScratchDirectoryAndReportsFreeSpace() async {
        let missing = FileManager.default.temporaryDirectory
            .appendingPathComponent("optimisarr-probe-missing-\(UUID().uuidString)/nested", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: missing.deletingLastPathComponent()) }
        let runner = ScriptedRunner([
            "encoders": (0, listing), "filters": (0, "libvmaf"),
            "hevc_videotoolbox": (0, ""),
            "hwaccels": (0, "Hardware acceleration methods:\nvideotoolbox"),
            "decode": (0, ""),
        ])
        let prober = CapabilityProber(
            ffmpeg: URL(fileURLWithPath: "/fake/ffmpeg"),
            runner: runner,
            scratchDirectory: missing,
            native: nil
        )

        let capabilities = await prober.probe(name: "Mac")

        #expect(capabilities.vmaf == .cpu)
        #expect(capabilities.hardwareDecoders == ["videotoolbox"])
        #expect(capabilities.freeScratchBytes > 0)
        #expect(FileManager.default.fileExists(atPath: missing.path))
    }
}

private final class RecordingCapabilityHelper: NativeQualityExchanging, @unchecked Sendable {
    private let lock = NSLock()
    private var root: String?
    var scratchRoot: String? { lock.withLock { root } }
    func exchange(request: Data, expectedJobId: Int?, report: @escaping @Sendable (NativeQualityEvent) -> Void) async throws -> NativeQualityReply {
        let json = try JSONSerialization.jsonObject(with: request) as? [String: Any]
        lock.withLock { root = json?["scratchRoot"] as? String }
        return NativeQualityReply(type: "capabilities", jobId: nil, delivered: false, capacityBlocked: false,
            capabilities: NativeQualityCapabilityTests.proof)
    }
}
