import Foundation

/// Operational log lines ready to send to the main container.
public struct DeviceLogBatch: Sendable, Equatable {
    public let sessionId: String
    public let lines: [String]
    public let endsAt: Int64
}

/// On-device operational logs for this Mac (startup, pairing, status transitions, capability and
/// storage notices), spooled on disk until the main container acknowledges them.
///
/// Mirrors the main container's server log so every worker can be diagnosed from one place.
/// Logging never holds up or fails a check-in or job.
public final class DeviceLogSpool: @unchecked Sendable {
    public static let maximumBytes: Int64 = 2 * 1024 * 1024
    static let compactThresholdBytes: Int64 = 64 * 1024
    static let maximumTextLength = 16 * 1024
    static let linesPerBatch = 200
    public static let bytesPerBatch = 160 * 1024
    static let keepPreviousRuns: TimeInterval = 24 * 60 * 60

    public static let shared = DeviceLogSpool(directory: defaultDirectory)

    public static var defaultDirectory: URL {
        let process = ProcessInfo.processInfo
        if let path = process.environment["OPTIMISARR_DEVICE_LOG_DIR"] {
            return URL(fileURLWithPath: path, isDirectory: true)
        }
        if process.environment["XCTestConfigurationFilePath"] != nil
            || ["xctest", "swiftpm-testing-helper"].contains(process.processName) {
            return FileManager.default.temporaryDirectory
                .appendingPathComponent("optimisarr-test-device-logs-\(process.processIdentifier)", isDirectory: true)
        }
        return FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("OptimisarrSidecar/DeviceLogs", isDirectory: true)
    }

    private final class RunFile: @unchecked Sendable {
        let sessionId: String
        let path: URL
        let current: Bool
        var sequence: Int64 = 0
        var written: Int64 = 0
        var sent: Int64 = 0
        var full = false

        init(sessionId: String, path: URL, current: Bool) {
            self.sessionId = sessionId
            self.path = path
            self.current = current
        }
    }

    private let directory: URL?
    private let maximumBytes: Int64
    private let bytesPerBatch: Int
    private let now: @Sendable () -> Date
    private let gate = NSLock()
    private let currentSession: String
    private var runs: [String: RunFile] = [:]
    private var loaded = false
    private var unsupported = false
    private var level: String?
    private var sending = false

    public init(
        directory: URL? = nil,
        maximumBytes: Int64 = DeviceLogSpool.maximumBytes,
        bytesPerBatch: Int = DeviceLogSpool.bytesPerBatch,
        now: @escaping @Sendable () -> Date = Date.init
    ) {
        self.directory = directory
        self.maximumBytes = maximumBytes
        self.bytesPerBatch = bytesPerBatch
        self.now = now
        self.currentSession = UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()
    }

    public var wanted: Bool { gate.withLock { directory != nil && level != nil && !unsupported } }

    public var verbose: Bool { gate.withLock { level?.caseInsensitiveCompare("Verbose") == .orderedSame } }

    public func serverWants(_ level: String?) { gate.withLock { self.level = level } }

    public func markUnsupported() { gate.withLock { self.unsupported = true } }

    func beginSending() -> Bool {
        gate.withLock {
            if sending { return false }
            sending = true
            return true
        }
    }

    func endSending() { gate.withLock { sending = false } }

    public func write(
        level: JobLogLevel,
        category: String,
        code: String,
        text: String,
        verboseOnly: Bool = false
    ) {
        guard let directory else { return }
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        gate.withLock {
            if unsupported { return }
            if verboseOnly && !(self.level?.caseInsensitiveCompare("Verbose") == .orderedSame) { return }
            load()
            let run = currentRun(in: directory)
            if run.full { return }

            var cleanLevel = level
            var cleanCode = code.trimmingCharacters(in: .whitespacesAndNewlines)
            if cleanCode.isEmpty { cleanCode = "sidecar.note" }
            let cleanCategory = category.trimmingCharacters(in: .whitespacesAndNewlines)
            var cleanText = trimmed
            if cleanText.count > Self.maximumTextLength {
                cleanText = Self.truncateKeepingEnds(cleanText, maxLength: Self.maximumTextLength)
            }

            let needed = Int64(cleanText.utf8.count) + 128
            if run.written + needed > maximumBytes {
                run.full = true
                cleanLevel = .warning
                cleanCode = "sidecar.logFull"
                cleanText = "Local device log spool is full while waiting for the server. New lines pause until the backlog is delivered."
            }

            let payload: [String: Any] = [
                "sequence": run.sequence + 1,
                "time": JobLogSpool.timestamp(now()),
                "level": cleanLevel.rawValue,
                "kind": JobLogKind.step.rawValue,
                "code": cleanCode,
                "text": cleanText,
                "values": ["category": cleanCategory.isEmpty ? "sidecar" : cleanCategory],
            ]
            guard var encoded = try? JSONSerialization.data(withJSONObject: payload, options: [.withoutEscapingSlashes]) else { return }
            encoded.append(0x0A)

            var before = run.written
            do {
                try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
                if Self.isSymlink(directory) || Self.isSymlink(run.path) { return }
                if !FileManager.default.fileExists(atPath: run.path.path) {
                    FileManager.default.createFile(atPath: run.path.path, contents: nil, attributes: [.posixPermissions: 0o600])
                }
                let handle = try FileHandle(forWritingTo: run.path)
                defer { try? handle.close() }
                before = Int64(try handle.seekToEnd())
                if before < run.sent { run.sent = before }
                try handle.write(contentsOf: encoded)
                run.sequence += 1
                run.written = before + Int64(encoded.count)
            } catch {
                _ = Self.truncate(run.path, to: before)
            }
        }
    }

    public func next() -> DeviceLogBatch? {
        guard wanted else { return nil }
        return gate.withLock {
            load()
            let ordered = runs.values.sorted { !$0.current && $1.current }
            for run in ordered {
                if run.sent < run.written {
                    let (batch, readError) = read(run)
                    if readError { continue }
                    if let batch, !batch.lines.isEmpty { return batch }
                    if let batch { run.sent = max(run.sent, batch.endsAt) }
                }
                if !run.current { remove(run) }
            }
            return nil
        }
    }

    public func sent(_ batch: DeviceLogBatch) {
        gate.withLock {
            guard let run = runs[batch.sessionId] else { return }
            run.sent = max(run.sent, batch.endsAt)
            if !run.current && run.sent >= run.written {
                remove(run)
            } else if run.current && run.sent >= run.written && (run.full || run.written >= Self.compactThresholdBytes) {
                if Self.truncate(run.path, to: 0) {
                    run.written = 0
                    run.sent = 0
                    run.full = false
                }
            }
        }
    }

    public func clear() {
        guard directory != nil else { return }
        gate.withLock {
            load()
            for run in Array(runs.values) { remove(run) }
            unsupported = false
        }
    }

    private func currentRun(in directory: URL) -> RunFile {
        if let existing = runs[currentSession] { return existing }
        let run = RunFile(
            sessionId: currentSession,
            path: directory.appendingPathComponent("device-\(currentSession).jsonl"),
            current: true
        )
        runs[currentSession] = run
        return run
    }

    private func load() {
        guard !loaded, let directory, !Self.isSymlink(directory) else { return }
        loaded = true
        guard let entries = try? FileManager.default.contentsOfDirectory(
            at: directory,
            includingPropertiesForKeys: [.contentModificationDateKey, .fileSizeKey, .isSymbolicLinkKey],
            options: [.skipsHiddenFiles]
        ) else { return }
        let cutoff = now().addingTimeInterval(-Self.keepPreviousRuns)
        for url in entries where url.pathExtension == "jsonl" {
            let values = try? url.resourceValues(forKeys: [.contentModificationDateKey, .fileSizeKey, .isSymbolicLinkKey])
            if values?.isSymbolicLink == true { continue }
            let stem = url.deletingPathExtension().lastPathComponent
            guard stem.hasPrefix("device-") else { continue }
            let sessionId = String(stem.dropFirst("device-".count)).lowercased()
            guard Self.isValidSessionId(sessionId), sessionId != currentSession else { continue }
            let modified = values?.contentModificationDate ?? .distantPast
            let size = Int64(values?.fileSize ?? 0)
            if modified < cutoff || size == 0 || size > maximumBytes * 2 {
                try? FileManager.default.removeItem(at: url)
                continue
            }
            let run = RunFile(sessionId: sessionId, path: url, current: false)
            run.written = size
            runs[sessionId] = run
        }
    }

    private func read(_ run: RunFile) -> (DeviceLogBatch?, Bool) {
        if Self.isSymlink(run.path) || !FileManager.default.fileExists(atPath: run.path.path) {
            return (DeviceLogBatch(sessionId: run.sessionId, lines: [], endsAt: run.written), false)
        }
        guard let data = try? Data(contentsOf: run.path) else { return (nil, true) }
        let start = Int(min(run.sent, Int64(data.count)))
        var cursor = start
        var lines: [String] = []
        var bytes = 0
        var endsAt = run.sent
        while cursor < data.count {
            guard let nl = data[cursor...].firstIndex(of: 0x0A) else { break }
            let slice = data[cursor..<nl]
            let nextOffset = Int64(nl + 1)
            cursor = nl + 1
            guard let line = String(data: slice, encoding: .utf8),
                  Self.isValidJSONObject(slice) else {
                endsAt = nextOffset
                continue
            }
            if !lines.isEmpty && (lines.count >= Self.linesPerBatch || bytes + line.utf8.count > bytesPerBatch) {
                break
            }
            lines.append(line)
            bytes += line.utf8.count
            endsAt = nextOffset
        }
        return (DeviceLogBatch(sessionId: run.sessionId, lines: lines, endsAt: endsAt), false)
    }

    private func remove(_ run: RunFile) {
        runs.removeValue(forKey: run.sessionId)
        guard !Self.isSymlink(run.path) else { return }
        try? FileManager.default.removeItem(at: run.path)
    }

    private static func isValidSessionId(_ value: String) -> Bool {
        value.count == 32 && value.unicodeScalars.allSatisfy { scalar in
            (scalar.value >= 0x30 && scalar.value <= 0x39) || (scalar.value >= 0x61 && scalar.value <= 0x66)
        }
    }

    private static func isSymlink(_ url: URL) -> Bool {
        (try? FileManager.default.attributesOfItem(atPath: url.path)[.type] as? FileAttributeType) == .typeSymbolicLink
    }

    private static func isValidJSONObject(_ data: Data) -> Bool {
        guard !data.isEmpty,
              let parsed = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return false }
        return !parsed.isEmpty
    }

    @discardableResult
    private static func truncate(_ url: URL, to offset: Int64) -> Bool {
        guard !isSymlink(url), !isSymlink(url.deletingLastPathComponent()),
              let handle = try? FileHandle(forWritingTo: url) else { return false }
        defer { try? handle.close() }
        do {
            try handle.truncate(atOffset: UInt64(max(0, offset)))
            return true
        } catch {
            return false
        }
    }

    private static func truncateKeepingEnds(_ text: String, maxLength: Int) -> String {
        guard text.count > maxLength else { return text }
        let head = maxLength / 3
        let tail = maxLength - head
        let omitted = max(0, text.count - head - tail)
        return "\(text.prefix(head))\n… \(omitted) characters in the middle left out …\n\(text.suffix(tail))"
    }
}
