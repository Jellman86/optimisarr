import Foundation
import Testing
@testable import SidecarCore

/// Asks the bundled FFmpeg whether it opens the log the escaped path names. Skipped unless
/// `OPTIMISARR_FFMPEG` points at one:
///
///     OPTIMISARR_FFMPEG=$(pwd)/vendor/ffmpeg swift test --filter LiveFilterPath
@Suite("Live filter path", .enabled(if: ProcessInfo.processInfo.environment["OPTIMISARR_FFMPEG"] != nil))
struct LiveFilterPathTests {
    private let ffmpeg = URL(fileURLWithPath: ProcessInfo.processInfo.environment["OPTIMISARR_FFMPEG"] ?? "")

    @Test("a measurement and the capability probe both write a real VMAF log", arguments: [
        "O'Brien's", "vol:1", "my dir", "dir\\sub", "a,b", "a;b", "a[b", "a]b", "O'Brien [vol:1],a;b\\c = d",
    ])
    func writesLog(folder: String) async throws {
        let root = FileManager.default.temporaryDirectory
            .appendingPathComponent("optimisarr-filter-path-\(UUID().uuidString)", isDirectory: true)
        let scratch = root.appendingPathComponent(folder, isDirectory: true)
        try FileManager.default.createDirectory(at: scratch, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let runner = ProcessCommandRunner()
        let clip = scratch.appendingPathComponent("clip.mkv")
        let made = await runner.run(ffmpeg, [
            "-v", "error", "-f", "lavfi", "-i", "testsrc2=s=320x240:r=24:d=0.25,format=yuv420p", "-c:v", "libx264", clip.path,
        ])
        #expect(made.exitCode == 0, "\(made.output)")

        let log = scratch.appendingPathComponent("vmaf.json")
        let command = try MeasurementCommand.validate([
            "-nostdin", "-v", "error", "-i", "{{distorted}}", "-i", "{{reference}}",
            "-lavfi", "[0:v][1:v]libvmaf=model=version=vmaf_v0.6.1:n_threads=1:log_fmt=json:log_path={{log}}:shortest=1:repeatlast=0",
            "-f", "null", "-",
        ])
        let measured = await runner.run(ffmpeg, command.materialise(distorted: clip, reference: clip, log: log))

        #expect(measured.exitCode == 0, "\(measured.output)")
        let document = try JSONSerialization.jsonObject(with: Data(contentsOf: log)) as? [String: Any]
        #expect((document?["frames"] as? [Any])?.count == 6)

        let probed = await CapabilityProber(ffmpeg: ffmpeg, scratchDirectory: scratch, native: nil).probe(name: "Mac")
        #expect(probed.vmaf == .cpu)
    }
}
