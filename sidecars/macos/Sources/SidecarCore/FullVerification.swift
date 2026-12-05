import Foundation

public struct FullVerificationContract: Codable, Sendable, Equatable {
    public let version: Int
    public let id: String
    public let measureAudio: Bool
    public var measureAudioQuality: Bool? = nil
    public var soundtrackQuality: SoundtrackQualityRequest? = nil
    public var countVideoFrames: Bool? = nil
}

public struct VerificationDecode: Codable, Sendable, Equatable {
    public let healthy: Bool
    public let error: String?
    public let errorCount: Int
}

public struct VerificationTimestamps: Codable, Sendable, Equatable {
    public let measured: Bool
    public let nonMonotonicCount: Int
    public let firstRegressionDetail: String?
    public let lastPresentationSeconds: Double?
    public var firstPresentationSeconds: Double? = nil
}

public struct VerificationLoudness: Codable, Sendable, Equatable {
    public let measured: Bool
    public let integratedLufs: Double?
    public let truePeakDbtp: Double?
    public let error: String?
    public var truePeakIsSilent: Bool? = nil
}

public struct FullVerificationEvidence: Codable, Sendable {
    public let contractId: String
    public let sourceSha256: String
    public let candidateSha256: String
    public var sourceProbe: String?
    public var candidateProbe: String?
    public var decode: VerificationDecode?
    public var sourceVideo: VerificationTimestamps?
    public var candidateVideo: VerificationTimestamps?
    public var sourceAudio: VerificationTimestamps?
    public var candidateAudio: VerificationTimestamps?
    public var sourceLoudness: VerificationLoudness?
    public var candidateLoudness: VerificationLoudness?
    public var audioQuality: RemoteAudioQualityEvidence?
    public var soundtrackQuality: SoundtrackQualityReport?
    public var error: String?
    public var sourceDecodedFrameCount: Int?
    public var candidateDecodedFrameCount: Int?
}

/// Reduces arbitrarily long packet streams without returning them to the server or retaining them in RAM.
struct VerificationTimestampAccumulator {
    var count = 0
    var regressions = 0
    var previousDts: Double?
    var earliestPts: Double?
    var earliestDts: Double?
    var latestPts: Double?
    var lastPresentation: Double?
    var firstRegression: String?

    mutating func append(_ line: String) {
        let fields = line.split(separator: ",", omittingEmptySubsequences: false)
        func number(_ index: Int) -> Double? {
            guard fields.indices.contains(index), let value = Double(fields[index].trimmingCharacters(in: .whitespaces)), value.isFinite else { return nil }
            return value
        }
        let pts = number(0), dts = number(1)
        if pts != nil || dts != nil { count += 1 }
        if let pts {
            earliestPts = earliestPts.map { min($0, pts) } ?? pts
            let endpoint = pts + max(0, number(2) ?? 0)
            // Reordered packets can carry a long decode span that does not extend presentation.
            if latestPts == nil || pts > latestPts! {
                latestPts = pts
                lastPresentation = endpoint
            } else if pts == latestPts {
                lastPresentation = max(lastPresentation ?? endpoint, endpoint)
            }
        }
        if let dts {
            earliestDts = earliestDts.map { min($0, dts) } ?? dts
            if let previousDts, dts < previousDts {
                regressions += 1
                if firstRegression == nil { firstRegression = "decode timestamp went from \(previousDts)s back to \(dts)s" }
            }
            previousDts = dts
        }
    }

    var result: VerificationTimestamps {
        VerificationTimestamps(measured: count > 0, nonMonotonicCount: regressions,
            firstRegressionDetail: firstRegression, lastPresentationSeconds: lastPresentation,
            firstPresentationSeconds: earliestPts ?? earliestDts)
    }
}

public struct FullVerification: Sendable {
    // Uppercase V excludes attached artwork, matching the server's primary-video probe.
    static let movingPictureStreamSpecifier = "V:0"
    let runner: any TranscodeRunner
    public init(runner: any TranscodeRunner = ProcessTranscodeRunner()) { self.runner = runner }

    static func decodeArguments(file: URL) -> [String] {
        // Keep the null muxer from rounding valid pictures onto a coarse output clock,
        // and flush immediately (1 microsecond; 0 means unlimited) so multi-stream 4K files
        // do not buffer seconds of uncompressed frames in memory.
        // Candidate packet timestamps are checked independently, without repairing them.
        ["-nostdin", "-xerror", "-v", "error", "-i", file.path,
         "-map", "0:V?", "-map", "0:a?",
         "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
         "-max_interleave_delta", "1", "-f", "null", "-"]
    }

    public func measure(contract: FullVerificationContract, ffmpeg: URL, ffprobe: URL?, source: URL,
                        candidate: URL, scratch: URL, sourceHash: String, candidateHash: String) async throws -> FullVerificationEvidence {
        var evidence = FullVerificationEvidence(contractId: contract.id, sourceSha256: sourceHash, candidateSha256: candidateHash)
        do {
            guard [1, 2, 3].contains(contract.version), contract.version != 3 || contract.soundtrackQuality != nil, let ffprobe else { throw Failure("This worker cannot run the requested full verification contract.") }
            evidence.sourceProbe = try await probe(ffprobe, file: source, scratch: scratch, name: "source")
            evidence.candidateProbe = try await probe(ffprobe, file: candidate, scratch: scratch, name: "candidate", writtenByFfmpeg: true)
            // The runner retains a bounded diagnostic tail. Stop on decode errors so a later
            // flood of harmless muxer notes cannot evict corruption and produce a false pass.
            let decoded = try await runner.run(ffmpeg, Self.decodeArguments(file: candidate)) { _ in }
            evidence.decode = Self.parseDecode(decoded.stderr, exitCode: decoded.exitCode)
            evidence.sourceAudio = try await timestamps(ffprobe, file: source, stream: "a:0", scratch: scratch, name: "source-audio")
            if contract.version == 2 {
                evidence.candidateAudio = try await timestamps(ffprobe, file: candidate, stream: "a:0", scratch: scratch, name: "candidate-audio")
            } else {
                evidence.sourceVideo = try await timestamps(ffprobe, file: source, stream: Self.movingPictureStreamSpecifier, scratch: scratch, name: "source-video", generateMissingPts: true)
                evidence.candidateVideo = try await timestamps(ffprobe, file: candidate, stream: Self.movingPictureStreamSpecifier, scratch: scratch, name: "candidate-video")
                // Strict server verification consumes this evidence without re-reading media. Confirm
                // a short source packet scan here so a transient read is not blamed on the original.
                if Self.needsSourceVideoConfirmation(video: evidence.sourceVideo, audio: evidence.sourceAudio,
                    sourceProbe: evidence.sourceProbe) {
                    let confirmed = try await timestamps(ffprobe, file: source, stream: Self.movingPictureStreamSpecifier,
                        scratch: scratch, name: "source-video-confirmation", generateMissingPts: true)
                    if confirmed.measured && confirmed.lastPresentationSeconds != nil { evidence.sourceVideo = confirmed }
                }
            }
            if contract.measureAudio {
                evidence.sourceLoudness = try await loudness(ffmpeg, file: source)
                evidence.candidateLoudness = try await loudness(ffmpeg, file: candidate)
            }
            if contract.version == 2, contract.measureAudioQuality == true, evidence.decode?.healthy == true,
               let sourceProbe = evidence.sourceProbe, let candidateProbe = evidence.candidateProbe {
                let override = ProcessInfo.processInfo.environment["OPTIMISARR_AUDIO_QUALITY"]
                let metric = override.map { URL(fileURLWithPath: $0) }
                    ?? ffmpeg.deletingLastPathComponent().appendingPathComponent("optimisarr-audio-quality")
                evidence.audioQuality = try await AudioQualityAssessment(runner: runner).measure(
                    ffmpeg: ffmpeg, ffprobe: ffprobe, metric: metric, source: source, candidate: candidate,
                    sourceProbe: sourceProbe, candidateProbe: candidateProbe, scratch: scratch)
            }
            if contract.version == 3, let request = contract.soundtrackQuality,
               let sourceProbe = evidence.sourceProbe, let candidateProbe = evidence.candidateProbe {
                let metric = ProcessInfo.processInfo.environment["OPTIMISARR_AUDIO_QUALITY"].map { URL(fileURLWithPath: $0) }
                    ?? ffmpeg.deletingLastPathComponent().appendingPathComponent("optimisarr-audio-quality")
                evidence.soundtrackQuality = try await SoundtrackQualityAssessment(runner: runner).measure(
                    ffmpeg: ffmpeg, ffprobe: ffprobe, metric: metric, source: source, candidate: candidate,
                    sourceProbe: sourceProbe, candidateProbe: candidateProbe, request: request,
                    healthy: evidence.decode?.healthy == true, scratch: scratch)
            }
            if contract.countVideoFrames == true {
                guard contract.version != 2 else { throw Failure("Picture counts require a video contract.") }
                evidence.sourceDecodedFrameCount = try await pictureCount(ffprobe, file: source, scratch: scratch, name: "source")
                evidence.candidateDecodedFrameCount = try await pictureCount(ffprobe, file: candidate, scratch: scratch, name: "candidate")
                guard evidence.sourceDecodedFrameCount != nil, evidence.candidateDecodedFrameCount != nil else {
                    throw Failure("Complete decoded picture counts are required; packet counts cannot prove picture retention.")
                }
            }
            let scans = contract.version == 2
                ? [("source-audio", evidence.sourceAudio), ("candidate-audio", evidence.candidateAudio)]
                : [("source-video", evidence.sourceVideo), ("candidate-video", evidence.candidateVideo)]
            for (name, scan) in scans {
                guard let scan, scan.measured, let endpoint = scan.lastPresentationSeconds, endpoint.isFinite else {
                    throw Failure("\(name): no complete presentation timestamp measurement was returned.")
                }
            }
        } catch is CancellationError { throw CancellationError() }
          catch { evidence.error = "Full verification could not complete: \(error)" }
        try Task.checkCancellation()
        return evidence
    }

    static func parsePictureCount(_ text: String) -> Int? {
        guard let value = Int(text.trimmingCharacters(in: .whitespacesAndNewlines).trimmingCharacters(in: CharacterSet(charactersIn: ","))),
              value > 0, value <= Int32.max else { return nil }
        return value
    }

    static func pictureCountArguments(file: URL, output: URL) -> [String] {
        ["-v", "error", "-select_streams", movingPictureStreamSpecifier, "-count_frames",
         "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", "-o", output.path, file.path]
    }

    private func pictureCount(_ ffprobe: URL, file: URL, scratch: URL, name: String) async throws -> Int? {
        let output = scratch.appendingPathComponent("verification-\(name)-pictures.csv")
        defer { try? FileManager.default.removeItem(at: output) }
        let result = try await runner.run(ffprobe, Self.pictureCountArguments(file: file, output: output)) { _ in }
        guard result.exitCode == 0 else { throw Failure("\(name) picture count failed (\(result.exitCode)).") }
        let size = (try FileManager.default.attributesOfItem(atPath: output.path)[.size] as? NSNumber)?.intValue ?? 0
        guard size > 0, size <= 128 else { return nil }
        return Self.parsePictureCount(try String(contentsOf: output, encoding: .utf8))
    }

    private func probe(_ ffprobe: URL, file: URL, scratch: URL, name: String, writtenByFfmpeg: Bool = false) async throws -> String {
        let output = scratch.appendingPathComponent("verification-\(name).json")
        defer { try? FileManager.default.removeItem(at: output) }
        let result = try await runner.run(ffprobe, ["-v", "error", "-show_format", "-show_streams", "-of", "json", "-o", output.path, file.path]) { _ in }
        guard result.exitCode == 0 else { throw Failure("ffprobe failed: \(result.stderr)") }
        let size = (try FileManager.default.attributesOfItem(atPath: output.path)[.size] as? NSNumber)?.intValue ?? 0
        guard size > 0 && size <= 1024 * 1024 else { throw Failure("ffprobe evidence is empty or exceeds 1 MiB.") }
        var metadata = try String(contentsOf: output, encoding: .utf8)
        for index in FlacStreamInfoProbe.requiredAudioIndexes(metadata, writtenByFfmpeg: writtenByFfmpeg) {
            try Task.checkCancellation()
            let extra = scratch.appendingPathComponent("verification-\(name)-flac-\(index).json")
            defer { try? FileManager.default.removeItem(at: extra) }
            var args = FlacStreamInfoProbe.arguments(file: file, audioIndex: index)
            args.insert(contentsOf: ["-o", extra.path], at: args.count - 1)
            let targeted = try await runner.run(ffprobe, args) { _ in }
            guard targeted.exitCode == 0 else { continue }
            let bytes = (try FileManager.default.attributesOfItem(atPath: extra.path)[.size] as? NSNumber)?.intValue ?? 0
            guard bytes > 0, bytes <= FlacStreamInfoProbe.maximumTrackProbeBytes else { continue }
            metadata = FlacStreamInfoProbe.withStreamInfo(metadata, audioIndex: index,
                trackProbe: try String(contentsOf: extra, encoding: .utf8))
        }
        return metadata
    }

    private func timestamps(_ ffprobe: URL, file: URL, stream: String, scratch: URL, name: String,
                            generateMissingPts: Bool = false) async throws -> VerificationTimestamps {
        let output = scratch.appendingPathComponent("verification-\(name).csv")
        defer { try? FileManager.default.removeItem(at: output) }
        // VC-1 sources can carry only DTS. Match the encoder's input demuxing so their
        // presentation span is measured; candidates must retain their own timestamps.
        let inputFlags = generateMissingPts ? ["-fflags", "+genpts"] : []
        let result = try await runner.run(ffprobe, inputFlags + ["-v", "error", "-select_streams", stream,
            "-show_entries", "packet=pts_time,dts_time,duration_time", "-of", "csv=p=0", "-o", output.path, file.path]) { _ in }
        guard result.exitCode == 0 else { throw Failure("\(name) timestamp probe failed (\(result.exitCode)): \(result.stderr)") }
        let handle = try FileHandle(forReadingFrom: output)
        defer { try? handle.close() }
        var accumulator = VerificationTimestampAccumulator()
        var pending = Data()
        while let chunk = try handle.read(upToCount: 65536), !chunk.isEmpty {
            try Task.checkCancellation()
            pending.append(chunk)
            while let newline = pending.firstIndex(of: 10) {
                accumulator.append(String(decoding: pending[..<newline], as: UTF8.self))
                pending.removeSubrange(...newline)
            }
            guard pending.count <= 65536 else { throw Failure("Oversized timestamp row.") }
        }
        if !pending.isEmpty { accumulator.append(String(decoding: pending, as: UTF8.self)) }
        return accumulator.result
    }

    static func needsSourceVideoConfirmation(video: VerificationTimestamps?, audio: VerificationTimestamps?,
                                             sourceProbe: String?) -> Bool {
        guard let video, video.measured, let pictureEnd = video.lastPresentationSeconds,
              pictureEnd >= 0, pictureEnd.isFinite,
              let audio, audio.measured, let audioEnd = audio.lastPresentationSeconds,
              audioEnd > 0, audioEnd.isFinite else { return false }
        let streams = ((sourceProbe?.data(using: .utf8)).flatMap {
            (try? JSONSerialization.jsonObject(with: $0) as? [String: Any])?["streams"] as? [[String: Any]]
        }) ?? []
        func start(_ kind: String) -> Double {
            let stream = streams.first { stream in
                guard stream["codec_type"] as? String == kind else { return false }
                if kind == "video", let disposition = stream["disposition"] as? [String: Any],
                   (disposition["attached_pic"] as? Int) == 1 { return false }
                return true
            }
            let value = stream?["start_time"]
            return Double(value as? String ?? "") ?? (value as? Double) ?? 0
        }
        let videoSpan = max(0, pictureEnd - start("video"))
        let audioSpan = max(0, audioEnd - start("audio"))
        let shortfall = audioSpan - videoSpan
        return audioSpan > 0 && shortfall > 1 && shortfall / audioSpan > 0.02
    }

    private func loudness(_ ffmpeg: URL, file: URL) async throws -> VerificationLoudness {
        let result = try await runner.run(ffmpeg, ["-nostdin", "-hide_banner", "-nostats", "-v", "info",
            "-i", file.path, "-map", "0:a:0", "-af", "ebur128=peak=true", "-f", "null", "-"]) { _ in }
        return Self.parseLoudness(result.stderr, exitCode: result.exitCode)
    }

    static func parseLoudness(_ text: String, exitCode: Int32) -> VerificationLoudness {
        let summary = text.range(of: "Summary:", options: [.backwards, .caseInsensitive])
            .map { String(text[$0.lowerBound...]) } ?? text
        let peakText = summary.range(of: "True peak:", options: [.backwards, .caseInsensitive])
            .map { String(summary[$0.lowerBound...]) } ?? summary
        func last(_ expression: String, in section: String) -> Double? {
            guard let regex = try? NSRegularExpression(pattern: expression),
                  let match = regex.matches(in: section, range: NSRange(section.startIndex..., in: section)).last,
                  let range = Range(match.range(at: 1), in: section), let number = Double(section[range]), number.isFinite else { return nil }
            return number
        }
        let lufs = last(#"(?im)^\s*I:\s*(-?\d+(?:\.\d+)?)\s*LUFS\s*$"#, in: summary)
        let peak = last(#"(?im)^\s*Peak:\s*(-?\d+(?:\.\d+)?)\s*dBFS\s*$"#, in: peakText)
        let silent = summary.range(of: "True peak:", options: .caseInsensitive) != nil
            && peakText.range(of: #"(?im)^\s*Peak:\s*-inf\s*dBFS\s*$"#, options: .regularExpression) != nil
        return VerificationLoudness(measured: exitCode == 0 && lufs != nil, integratedLufs: lufs,
            truePeakDbtp: peak, error: exitCode == 0 && lufs != nil ? nil : "No complete EBU R128 measurement.",
            truePeakIsSilent: silent ? true : nil)
    }

    static func parseDecode(_ text: String, exitCode: Int32) -> VerificationDecode {
        var count = 0
        var first: String?
        var counted = false
        for raw in text.split(separator: "\n") {
            let line = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !line.isEmpty else { continue }
            if let range = line.range(of: "Last message repeated ", options: .caseInsensitive) {
                if counted, let repeats = Int(line[range.upperBound...].prefix(while: { $0.isNumber })) {
                    count = min(Int(Int32.max), count + min(repeats, Int(Int32.max)))
                }
                continue
            }
            counted = line.range(of: "non monotonically increasing dts", options: .caseInsensitive) == nil
            if counted { count += 1; if first == nil { first = line } }
        }
        if exitCode != 0 && count == 0 { count = 1; first = "Software decode failed (\(exitCode))." }
        return VerificationDecode(healthy: count == 0, error: first, errorCount: count)
    }

    private struct Failure: Error, CustomStringConvertible {
        let description: String
        init(_ description: String) { self.description = description }
    }
}
