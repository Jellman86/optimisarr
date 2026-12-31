import Foundation

/// Runs a command and returns what it said. Behind a protocol so probing can be tested without a
/// real ffmpeg — the parsing and the confirmation policy are the parts worth pinning, and neither
/// needs an 80MB binary present to verify.
public protocol CommandRunner: Sendable {
    func run(_ executable: URL, _ arguments: [String]) async -> (exitCode: Int32, output: String)
}

public struct ProcessCommandRunner: CommandRunner {
    public init() {}

    public func run(_ executable: URL, _ arguments: [String]) async -> (exitCode: Int32, output: String) {
        let process = Process()
        process.executableURL = executable
        process.arguments = arguments

        let pipe = Pipe()
        pipe.sealFromOtherChildren()
        process.standardOutput = pipe
        process.standardError = pipe

        let record = ToolRunRecord.begin(executable, arguments)
        do {
            try process.run()
        } catch {
            record?.completed(-1, output: error.localizedDescription)
            return (-1, error.localizedDescription)
        }

        let data = pipe.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        let output = String(decoding: data, as: UTF8.self)
        record?.completed(process.terminationStatus, output: output)
        return (process.terminationStatus, output)
    }
}

/// Works out what this Mac can actually do.
///
/// Two stages, matching the server's `HardwareCapabilityService`: parse `ffmpeg -encoders` for a
/// cheap first pass, then confirm every encoder with a real throwaway encode. Every Apple
/// ffmpeg build lists VideoToolbox whether or not this particular machine can open it, so listing
/// alone would have the sidecar advertise encoders that fail on first use — and a job scheduled
/// against a false capability is a job that can only fail.
public struct CapabilityProber: Sendable {
    private let runner: CommandRunner
    private let ffmpeg: URL?
    private let scratchDirectory: URL
    private let native: NativeQualityCapabilityProber?

    /// Dedicated Optimisarr-owned directory for throwaway capability probes beside `work` under
    /// Application Support. Keeping probes out of shared `$TMPDIR` prevents unrelated apps'
    /// 4,096-entry clutter from tripping `ScanLimited` and avoids macOS's periodic temp cleaner
    /// removing `root.lock` from `.optimisarr-native`. Test runners stay in a per-process temp
    /// directory so tests never touch an installed worker's support folder.
    public static func defaultScratchDirectory() -> URL {
        let process = ProcessInfo.processInfo
        let isTestProcess = process.environment["XCTestConfigurationFilePath"] != nil
            || ["xctest", "swiftpm-testing-helper"].contains(process.processName)
        return defaultScratchDirectory(
            isTestProcess: isTestProcess,
            processIdentifier: process.processIdentifier,
            applicationSupport: FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first,
            temporary: FileManager.default.temporaryDirectory
        )
    }

    static func defaultScratchDirectory(
        isTestProcess: Bool,
        processIdentifier: Int32,
        applicationSupport: URL?,
        temporary: URL
    ) -> URL {
        if isTestProcess {
            return temporary
                .appendingPathComponent("optimisarr-test-capability-probe-\(processIdentifier)", isDirectory: true)
        }
        let base = applicationSupport ?? temporary
        return base.appendingPathComponent("OptimisarrSidecar/capability-probe", isDirectory: true)
    }

    public init(
        ffmpeg: URL? = CapabilityProber.bundledFfmpeg(),
        runner: CommandRunner = ProcessCommandRunner(),
        scratchDirectory: URL = CapabilityProber.defaultScratchDirectory(),
        native: NativeQualityCapabilityProber? = NativeQualityCapabilityProber.bundled()
    ) {
        self.ffmpeg = ffmpeg
        self.runner = runner
        self.scratchDirectory = scratchDirectory
        self.native = native
    }

    /// The ffmpeg shipped inside the app bundle.
    ///
    /// Bundled rather than found on the system so the worker's build matches the server's. The
    /// roadmap treats FFmpeg build as a scheduling criterion for good reason: the same encode
    /// settings must produce comparable output for the server's verification of a returned
    /// candidate to mean anything.
    public static func bundledFfmpeg() -> URL? { bundled("ffmpeg") }

    /// The ffprobe built alongside it, used to measure where a file's pictures start.
    public static func bundledFfprobe() -> URL? { bundled("ffprobe") }

    private static func bundled(_ name: String) -> URL? {
        guard let resource = Bundle.main.resourceURL?.appendingPathComponent(name),
              FileManager.default.isExecutableFile(atPath: resource.path)
        else {
            return nil
        }
        return resource
    }

    /// What this machine has proved. With no ffmpeg there is nothing to prove, so it reports
    /// nothing and the server's fail-closed matcher simply never offers it work.
    public func probe(name: String, maxConcurrency: Int = 1, nativeAllowed: Bool = true) async -> SidecarCapabilities {
        guard let ffmpeg else {
            return SidecarCapabilities.provenToday(name: name)
        }

        let listing = await runner.run(ffmpeg, ["-hide_banner", "-encoders"])
        guard listing.exitCode == 0 else {
            return await withNativeProof(.provenToday(name: name), maxConcurrency: maxConcurrency, allowed: nativeAllowed)
        }

        var proved: [String] = []
        for encoder in EncoderListParser.parse(listing.output) where EncoderListParser.needsConfirmation(encoder) {
            // A crash surfaces as a signal status rather than a clean error, and counts the same.
            let probe = await runner.run(ffmpeg, EncoderProbeCommand.arguments(for: encoder))
            guard probe.exitCode == 0 else { continue }
            proved.append(encoder)
        }

        var provedAudio: [String] = []
        for encoder in AudioEncoderListParser.parse(listing.output) {
            let probe = await runner.run(ffmpeg, AudioEncoderProbeCommand.arguments(for: encoder))
            guard probe.exitCode == 0 else { continue }
            provedAudio.append(encoder)
        }

        let filters = await runner.run(ffmpeg, ["-hide_banner", "-filters"])
        let vmaf = filters.exitCode == 0 && VmafSupportParser.parse(filters.output) != .none
            ? await provedV1(ffmpeg: ffmpeg) : VmafCapability.none

        let decoders = await provedHardwareDecoders(ffmpeg: ffmpeg, provedEncoders: proved)

        return await withNativeProof(SidecarCapabilities(
            name: name,
            videoEncoders: proved,
            audioEncoders: provedAudio,
            hardwareDecoders: decoders,
            vmaf: vmaf,
            freeScratchBytes: freeScratchBytes(),
            // Nothing to offer means nothing to accept. Reporting concurrency while advertising no
            // encoder would have the server see a live worker it can never actually use.
            maxConcurrency: proved.isEmpty && provedAudio.isEmpty ? 0 : maxConcurrency), maxConcurrency: maxConcurrency, allowed: nativeAllowed)
    }

    private func withNativeProof(_ capabilities: SidecarCapabilities, maxConcurrency: Int, allowed: Bool) async -> SidecarCapabilities {
        var proved = capabilities
        proved.perceptual = allowed ? await native?.probe(scratchRoot: scratchDirectory) : nil
        if proved.perceptual?.imageEncoders.isEmpty == false { proved.maxConcurrency = maxConcurrency }
        return proved
    }

    private func provedV1(ffmpeg: URL) async -> VmafCapability {
        ensureScratchDirectory()
        for model in ["vmaf_v1.0.16_3d0h", "vmaf_v1.0.16_1d5h_2160"] {
            let log = scratchDirectory.appendingPathComponent("optimisarr-vmaf-\(UUID().uuidString).json")
            defer { try? FileManager.default.removeItem(at: log) }
            let escapedLog = FilterPath.forFilterOption(log.path)
            let graph = "[0:v][1:v]libvmaf=model='version=\(model)\\:cambi.enc_width=320\\:cambi.enc_height=240\\:cambi.enc_bitdepth=10':n_threads=1:log_fmt=json:log_path=\(escapedLog):shortest=1:repeatlast=0"
            let result = await runner.run(ffmpeg, ["-nostdin", "-v", "error",
                "-f", "lavfi", "-i", "testsrc2=s=320x240:r=24:d=0.25,format=yuv420p10le",
                "-f", "lavfi", "-i", "testsrc2=s=320x240:r=24:d=0.25,format=yuv420p10le",
                "-lavfi", graph, "-f", "null", "-"])
            guard result.exitCode == 0, let data = try? Data(contentsOf: log),
                  let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let frames = root["frames"] as? [[String: Any]], !frames.isEmpty,
                  frames.allSatisfy({ frame in
                      guard let metrics = frame["metrics"] as? [String: Any], let score = metrics["vmaf"] as? Double else { return false }
                      return score.isFinite && score >= 0 && score <= 100
                  }) else { return .none }
        }
        return .cpu
    }

    /// Proves hardware decode rather than trusting the accelerator listing.
    ///
    /// Encodes a throwaway clip and decodes it back with VideoToolbox engaged. Both halves must
    /// succeed: listing an accelerator only says ffmpeg was compiled for it, and a decoder that
    /// cannot open is the same problem as an encoder that cannot — a job scheduled against it can
    /// only fail. Needs a proved hardware encoder to make the clip, so a machine with no hardware
    /// encode reports no hardware decode, which is conservative rather than exact.
    private func provedHardwareDecoders(ffmpeg: URL, provedEncoders: [String]) async -> [String] {
        let accelerators = await runner.run(ffmpeg, ["-hide_banner", "-hwaccels"])
        guard accelerators.exitCode == 0,
              !HardwareAcceleratorParser.parse(accelerators.output).isEmpty,
              let encoder = provedEncoders.first(where: { $0.hasSuffix("_videotoolbox") })
        else {
            return []
        }

        ensureScratchDirectory()
        let clip = scratchDirectory
            .appendingPathComponent("optimisarr-hwprobe-\(UUID().uuidString).mp4")
        defer { try? FileManager.default.removeItem(at: clip) }

        let encoded = await runner.run(
            ffmpeg, HardwareDecodeProbeCommand.encodeArguments(to: clip.path, using: encoder))
        guard encoded.exitCode == 0 else { return [] }

        let decoded = await runner.run(
            ffmpeg, HardwareDecodeProbeCommand.decodeArguments(from: clip.path))
        return decoded.exitCode == 0 ? ["videotoolbox"] : []
    }

    private func ensureScratchDirectory() {
        do {
            try FileManager.default.createDirectory(
                at: scratchDirectory,
                withIntermediateDirectories: true,
                attributes: [.posixPermissions: 0o700]
            )
        } catch {
            SidecarLog.storage.notice(
                "Could not prepare capability probe directory \(scratchDirectory.lastPathComponent, privacy: .public): \(error.localizedDescription, privacy: .public)")
        }
    }

    /// Real free space where the candidate would be written, not a guess. A worker that cannot hold
    /// the output has no business starting the encode, and the server checks this before offering.
    private func freeScratchBytes() -> Int64 {
        JobRunner.availableScratchBytes(at: scratchDirectory) ?? 0
    }
}
