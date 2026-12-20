import Foundation

/// How serious a line is. Named as the server names them, because the two sides are versioned apart.
public enum JobLogLevel: String, Sendable {
    case info = "Info", warning = "Warning", error = "Error"
}

/// What a line records: a step, a result, a command, or what a command printed.
public enum JobLogKind: String, Sendable {
    case step = "Step", result = "Result", command = "Command", output = "Output"
}

/// Lines ready to send, each already the JSON object the server will store.
public struct JobLogBatch: Sendable, Equatable {
    public let leaseId: String
    public let lines: [String]
    /// Where in the file this batch ends, so a confirmed batch is never sent again.
    public let endsAt: Int64
}

/// This Mac's part of its jobs' logs, kept on disk until the server confirms it has them. A lost
/// connection, sleep or a restart therefore delays lines rather than losing them. The server ignores
/// a line it already has, so after a restart a file is simply offered again from the start.
///
/// Logging never holds up or fails a job: anything that goes wrong here costs log lines only.
public final class JobLogSpool: @unchecked Sendable {
    public static let maximumBytes: Int64 = 10 * 1024 * 1024
    public static let reservedForSteps: Int64 = 1024 * 1024
    static let maximumTextLength = 16 * 1024
    static let linesPerBatch = 200
    public static let bytesPerBatch = 160 * 1024
    /// The server takes lines for a day after a job leaves this worker.
    static let keep: TimeInterval = 24 * 60 * 60

    public static let shared = JobLogSpool(directory: defaultDirectory)

    public static var defaultDirectory: URL {
        let process = ProcessInfo.processInfo
        if let path = process.environment["OPTIMISARR_JOB_LOG_DIR"] {
            return URL(fileURLWithPath: path, isDirectory: true)
        }
        // A test run on a Mac that is also a worker must never touch the real worker's waiting lines.
        if process.environment["XCTestConfigurationFilePath"] != nil
            || ["xctest", "swiftpm-testing-helper"].contains(process.processName) {
            return FileManager.default.temporaryDirectory
                .appendingPathComponent("optimisarr-test-job-logs-\(process.processIdentifier)", isDirectory: true)
        }
        return FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("OptimisarrSidecar/JobLogs", isDirectory: true)
    }

    final class Claim: @unchecked Sendable {
        let leaseId: String
        let path: URL
        var sequence: Int64 = 0
        var written: Int64 = 0
        var sent: Int64 = 0
        var open = false
        var detailStopped = false
        var full = false
        var dropped = false

        init(leaseId: String, path: URL) { self.leaseId = leaseId; self.path = path }
    }

    private let directory: URL?
    private let maximumBytes: Int64
    private let reservedForSteps: Int64
    private let bytesPerBatch: Int
    private let now: @Sendable () -> Date
    private let gate = NSLock()
    private var claims: [String: Claim] = [:]
    private var loaded = false
    private var level: String?
    private var sending = false

    /// - Parameter directory: nil keeps no log at all.
    public init(
        directory: URL? = nil,
        maximumBytes: Int64 = JobLogSpool.maximumBytes,
        reservedForSteps: Int64 = JobLogSpool.reservedForSteps,
        bytesPerBatch: Int = JobLogSpool.bytesPerBatch,
        now: @escaping @Sendable () -> Date = Date.init
    ) {
        self.directory = directory
        self.maximumBytes = maximumBytes
        self.reservedForSteps = reservedForSteps
        self.bytesPerBatch = bytesPerBatch
        self.now = now
    }

    /// False until a server has said which level it wants, so an older one is sent nothing.
    public var wanted: Bool { gate.withLock { directory != nil && level != nil } }

    var verbose: Bool { gate.withLock { level?.caseInsensitiveCompare("Verbose") == .orderedSame } }

    /// What the server's latest reply asked for, or nil when it did not say.
    public func serverWants(_ level: String?) { gate.withLock { self.level = level } }

    /// True when this caller may send, so two sends never offer the same lines at once.
    func beginSending() -> Bool {
        gate.withLock {
            if sending { return false }
            sending = true
            return true
        }
    }

    func endSending() { gate.withLock { sending = false } }

    /// Starts the log of a claim. Its lines can be written until the writer is closed.
    public func open(leaseId: String, credential: String?) -> JobLogWriter {
        guard let directory, let id = UUID(uuidString: leaseId) else {
            return JobLogWriter(spool: self, claim: nil, credential: credential)
        }
        let name = id.uuidString.lowercased()
        return gate.withLock {
            load()
            let claim = Claim(leaseId: name, path: directory.appendingPathComponent("\(name).jsonl"))
            claim.open = true
            claims[name] = claim
            return JobLogWriter(spool: self, claim: claim, credential: credential)
        }
    }

    func write(_ claim: Claim, _ level: JobLogLevel, _ kind: JobLogKind, _ code: String, _ text: String,
               _ values: [String: String]?) {
        gate.lock(); defer { gate.unlock() }
        guard let directory, self.level != nil, claim.open, !claim.dropped, !claim.full else { return }
        let isDetail = kind == .command || kind == .output
        if isDetail && claim.detailStopped { return }
        var (level, kind, code, text, values) = (level, kind, code, text, values)
        if text.count > Self.maximumTextLength {
            text = Self.truncateKeepingEnds(text, maxLength: Self.maximumTextLength)
        }
        let length = Int64(text.utf8.count)
        if isDetail && claim.written + length > maximumBytes - reservedForSteps {
            claim.detailStopped = true
            (level, kind, code, text, values) = (.info, .step, "worker.detailStopped",
                "This worker's part of the log is nearly full. Commands and tool output are left out from here.", nil)
        } else if claim.written + length > maximumBytes {
            claim.full = true
            (level, kind, code, text, values) = (.info, .step, "worker.logFull",
                "This worker's part of the log is full. Nothing more is recorded for it.", nil)
        }

        var object: [String: Any] = [
            "sequence": claim.sequence + 1, "time": Self.timestamp(now()), "level": level.rawValue,
            "kind": kind.rawValue, "code": code, "text": text,
        ]
        if let values { object["values"] = values }
        guard var line = try? JSONSerialization.data(withJSONObject: object, options: [.withoutEscapingSlashes]) else { return }
        line.append(0x0A)
        var handle: FileHandle?
        defer { try? handle?.close() }
        var before = UInt64(max(0, claim.written))
        do {
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true,
                                                    attributes: [.posixPermissions: 0o700])
            if !FileManager.default.fileExists(atPath: claim.path.path) {
                guard FileManager.default.createFile(atPath: claim.path.path, contents: nil,
                                                     attributes: [.posixPermissions: 0o600]) else { return }
            }
            let opened = try FileHandle(forWritingTo: claim.path)
            handle = opened
            before = try opened.seekToEnd()
            try opened.write(contentsOf: line)
            claim.sequence += 1
            claim.written = Int64(before) + Int64(line.count)
        } catch {
            // Cut back any partial line written before the error (e.g. ENOSPC) so the next write
            // never joins onto a half-written JSON object.
            if let opened = handle {
                try? opened.truncate(atOffset: before)
            }
            // A full disk or a missing folder costs this line, never the job.
        }
    }

    func close(_ claim: Claim) {
        gate.withLock {
            claim.open = false
            if claim.sent >= claim.written { remove(claim) }
        }
    }

    /// The next lines to send, oldest claim first, or nil when the server has them all.
    /// - Parameter leaseId: only this claim's, when given.
    public func next(leaseId: String? = nil) -> JobLogBatch? {
        let only = leaseId.flatMap { UUID(uuidString: $0)?.uuidString.lowercased() }
        return gate.withLock {
            guard directory != nil, level != nil else { return nil }
            load()
            let ordered = claims.values.filter { only == nil || $0.leaseId == only }
                .sorted { (modified($0.path) ?? .distantPast) < (modified($1.path) ?? .distantPast) }
            for claim in ordered {
                if claim.sent < claim.written {
                    switch read(claim) {
                    case .readError:
                        continue
                    case let .batch(batch):
                        if !batch.lines.isEmpty { return batch }
                        claim.sent = max(claim.sent, batch.endsAt)
                    }
                }
                // Nothing left that can be read, such as a last line cut short by a power cut.
                if !claim.open { remove(claim) }
            }
            return nil
        }
    }

    public func sent(_ batch: JobLogBatch) {
        gate.withLock {
            guard let claim = claims[batch.leaseId] else { return }
            claim.sent = max(claim.sent, batch.endsAt)
            if !claim.open && claim.sent >= claim.written { remove(claim) }
        }
    }

    /// The server will never take this claim's lines, so there is no reason to keep them.
    public func discard(leaseId: String) {
        let name = UUID(uuidString: leaseId)?.uuidString.lowercased() ?? leaseId
        gate.withLock { if let claim = claims[name] { remove(claim) } }
    }

    /// Forgets everything waiting. Paired again, this worker may be talking to another server.
    public func clear() {
        gate.withLock {
            load()
            for claim in Array(claims.values) { remove(claim) }
        }
    }

    private func remove(_ claim: Claim) {
        claim.dropped = true
        claims.removeValue(forKey: claim.leaseId)
        try? FileManager.default.removeItem(at: claim.path)
    }

    /// Picks up what an earlier run left behind.
    private func load() {
        guard !loaded, let directory else { return }
        loaded = true
        // Kept by versions before 0.2.31, which had a separate diagnostic journal.
        let old = directory.deletingLastPathComponent().appendingPathComponent("Diagnostics", isDirectory: true)
        try? FileManager.default.removeItem(at: old.appendingPathComponent("diagnostic-events.json"))
        try? FileManager.default.removeItem(at: old) // Only succeeds when nothing else is in it.
        guard let names = try? FileManager.default.contentsOfDirectory(atPath: directory.path) else { return }
        for name in names where name.hasSuffix(".jsonl") {
            let stem = String(name.dropLast(".jsonl".count))
            guard let id = UUID(uuidString: stem), id.uuidString.lowercased() == stem else { continue }
            let path = directory.appendingPathComponent(name)
            guard let attributes = try? FileManager.default.attributesOfItem(atPath: path.path),
                  attributes[.type] as? FileAttributeType == .typeRegular else { continue }
            let claim = Claim(leaseId: stem, path: path)
            claim.written = (attributes[.size] as? NSNumber)?.int64Value ?? 0
            let changed = attributes[.modificationDate] as? Date ?? .distantPast
            if now().timeIntervalSince(changed) > Self.keep { remove(claim) } else if claims[stem] == nil { claims[stem] = claim }
        }
    }

    private enum ReadOutcome {
        case batch(JobLogBatch)
        case readError
    }

    private func read(_ claim: Claim) -> ReadOutcome {
        let handle: FileHandle
        do {
            handle = try FileHandle(forReadingFrom: claim.path)
        } catch let error as NSError where error.domain == NSCocoaErrorDomain && error.code == NSFileReadNoSuchFileError {
            return .batch(JobLogBatch(leaseId: claim.leaseId, lines: [], endsAt: claim.written))
        } catch {
            return .readError
        }
        defer { try? handle.close() }
        do {
            try handle.seek(toOffset: UInt64(claim.sent))
            // Comfortably more than one batch, so every whole line that fits in one is here.
            guard let data = try handle.read(upToCount: bytesPerBatch * 3) else {
                return .batch(JobLogBatch(leaseId: claim.leaseId, lines: [], endsAt: claim.sent))
            }
            var lines: [String] = []
            var end = claim.sent
            var start = data.startIndex
            while lines.count < Self.linesPerBatch, let newline = data[start...].firstIndex(of: 0x0A) {
                let length = Int64(newline - start)
                if !lines.isEmpty && end - claim.sent + length > Int64(bytesPerBatch) { break }
                let slice = data[start..<newline]
                end += length + 1
                start = data.index(after: newline)
                if Self.isValidJsonObject(slice) {
                    lines.append(String(decoding: slice, as: UTF8.self))
                }
            }
            return .batch(JobLogBatch(leaseId: claim.leaseId, lines: lines, endsAt: end))
        } catch { return .readError }
    }

    private static func isValidJsonObject(_ data: Data) -> Bool {
        guard !data.isEmpty,
              let parsed = try? JSONSerialization.jsonObject(with: data, options: []),
              parsed is [String: Any] else { return false }
        return true
    }

    static func truncateKeepingEnds(_ text: String, maxLength: Int) -> String {
        guard text.count > maxLength else { return text }
        let head = maxLength / 3
        let tail = maxLength - head
        let omitted = max(0, text.count - head - tail)
        return "\(text.prefix(head))\n… \(omitted) characters in the middle left out …\n\(text.suffix(tail))"
    }

    private func modified(_ path: URL) -> Date? {
        (try? FileManager.default.attributesOfItem(atPath: path.path))?[.modificationDate] as? Date
    }

    static func timestamp(_ date: Date) -> String {
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return formatter.string(from: date)
    }
}

/// One claim's log. The work a job does reaches it through `JobLog`, without passing it along.
public final class JobLogWriter: @unchecked Sendable {
    private let spool: JobLogSpool
    private let claim: JobLogSpool.Claim?
    private let secrets: LogSecretFilter

    init(spool: JobLogSpool, claim: JobLogSpool.Claim?, credential: String?) {
        self.spool = spool
        self.claim = claim
        self.secrets = LogSecretFilter(known: [credential])
    }

    var verbose: Bool { spool.verbose }

    func write(_ level: JobLogLevel, _ kind: JobLogKind, _ code: String, _ text: String, _ values: [String: String]? = nil) {
        guard let claim, spool.wanted else { return }
        spool.write(claim, level, kind, code, secrets.clean(text), values)
    }

    /// Ends the claim's log. What is waiting stays on disk until the server has it.
    public func close() {
        if let claim { spool.close(claim) }
    }
}

/// The log of the job this work is being done for, if there is one.
public enum JobLog {
    @TaskLocal static var current: JobLogWriter?

    /// Runs `body` with every line it says going to `writer`'s log.
    public static func recording<T>(to writer: JobLogWriter, _ body: () async throws -> T) async rethrows -> T {
        try await $current.withValue(writer) { try await body() }
    }

    /// Adds a step to the log of the job this work is being done for.
    public static func say(_ code: String, _ text: String, level: JobLogLevel = .info) {
        current?.write(level, .step, "worker." + code, text)
    }
}

/// Removes anything that looks like a secret before a line is written. The server filters again.
struct LogSecretFilter: Sendable {
    static let replacement = "[removed]"
    private let known: [String]

    init(known secrets: [String?]) {
        // Anything shorter is as likely to be an ordinary word as a credential.
        known = Array(Set(secrets.compactMap { $0?.trimmingCharacters(in: .whitespaces) }.filter { $0.count >= 8 }
            .flatMap { [$0, $0.addingPercentEncoding(withAllowedCharacters: .alphanumerics) ?? $0] }))
            .sorted { $0.count > $1.count }
    }

    private static let patterns: [(NSRegularExpression, String)] = [
        (#"(://)[^/\s:@]*:[^/\s@]+@"#, "$1\(replacement)@"),
        (#"(\bBearer|\bAuthorization\s*[:=]\s*Basic)\s+(?!\[removed\])[A-Za-z0-9._~+/=-]{8,}"#, "$1 \(replacement)"),
        (#"((?<![A-Za-z])(?:x-plex-token|x-api-key|api[_-]?key|access[_-]?token|auth[_-]?token|token|password|passwd|secret|signature|sig)"?\s*[=:]\s*"?)(?!\[removed\])[^\s&"',;}]+"#, "$1\(replacement)"),
        (#"(\bpairing (?:code|PIN)\D{0,12})\d{4,}"#, "$1\(replacement)"),
    ].compactMap { pattern, template in
        (try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive])).map { ($0, template) }
    }

    func clean(_ text: String) -> String {
        var text = text
        for secret in known { text = text.replacingOccurrences(of: secret, with: Self.replacement) }
        for (pattern, template) in Self.patterns {
            text = pattern.stringByReplacingMatches(in: text, range: NSRange(text.startIndex..., in: text), withTemplate: template)
        }
        return text
    }
}

/// Writes one command to the log of the job it is run for, as the server and the other workers do.
/// Verbose records every command. Normal stays quiet unless a command fails, when its command line
/// and output are what explain the failure. It only observes: it can never change or fail a command.
final class ToolRunRecord: @unchecked Sendable {
    private static let counter = NSLock()
    nonisolated(unsafe) private static var lastRun: Int64 = 0
    private static let linesPerEntry = 40
    private static let longestWait: TimeInterval = 2
    private static let maxHeldLines = 200

    private let writer: JobLogWriter
    private let tool: String
    private let arguments: [String]
    private let values: [String: String]
    private let started = Date()
    private let gate = NSLock()
    private var commandWritten = false
    private var ended = false
    private var streamed = false
    private var partialLine = Data()
    private var held: [String] = []
    private var waiting: [String] = []
    private var lastWrite = Date()

    private init(writer: JobLogWriter, tool: String, arguments: [String]) {
        self.writer = writer
        self.tool = tool
        self.arguments = arguments
        let number = Self.counter.withLock { Self.lastRun += 1; return Self.lastRun }
        values = ["tool": tool, "run": String(number)]
        if writer.verbose { writeCommandLocked() }
    }

    /// Nil when this command is not part of a job, such as a capability check at launch.
    static func begin(_ executable: URL, _ arguments: [String]) -> ToolRunRecord? {
        JobLog.current.map { ToolRunRecord(writer: $0, tool: executable.deletingPathExtension().lastPathComponent, arguments: arguments) }
    }

    /// Streams stderr output line by line so Verbose logs appear live while a command runs,
    /// switching immediately when the server changes the log level mid-encode.
    func appendOutput(_ data: Data) {
        gate.lock(); defer { gate.unlock() }
        guard !ended, !data.isEmpty else { return }
        partialLine.append(data)
        while let breakIndex = partialLine.firstIndex(where: { $0 == 0x0A || $0 == 0x0D }) {
            let line = String(decoding: partialLine[..<breakIndex], as: UTF8.self)
            partialLine.removeSubrange(...breakIndex)
            recordLineLocked(line)
        }
        // Prevent unbounded buffering if a tool writes megabytes without a newline.
        if partialLine.count > JobLogSpool.maximumTextLength {
            let line = String(decoding: partialLine, as: UTF8.self)
            partialLine.removeAll(keepingCapacity: true)
            recordLineLocked(line)
        }
    }

    func completed(_ exitCode: Int32, output: String?) {
        gate.lock(); defer { gate.unlock() }
        guard !ended else { return }
        ended = true
        if !partialLine.isEmpty {
            let tail = String(decoding: partialLine, as: UTF8.self)
            partialLine.removeAll()
            recordLineLocked(tail)
        }
        let isVerbose = writer.verbose
        if !isVerbose && exitCode == 0 && !commandWritten { return }
        writeCommandLocked()
        flushHeldLocked()
        flushWaitingLocked()
        if !streamed, let output = output?.trimmingCharacters(in: .whitespacesAndNewlines), !output.isEmpty {
            writer.write(.info, .output, "tool.output", output, values)
        }
        writer.write(.info, .command, "tool.finished", exitCode == 0
            ? "\(tool) finished in \(seconds())" : "\(tool) exited with code \(exitCode) after \(seconds())", values)
    }

    func stopped() {
        gate.lock(); defer { gate.unlock() }
        guard !ended else { return }
        ended = true
        flushWaitingLocked()
        if commandWritten { writer.write(.info, .command, "tool.stopped", "\(tool) was stopped after \(seconds())", values) }
    }

    private func recordLineLocked(_ raw: String) {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, !Self.isProgressLine(trimmed) else { return }
        streamed = true
        if !writer.verbose {
            flushWaitingLocked()
            held.append(raw)
            if held.count > Self.maxHeldLines { held.removeFirst(held.count - Self.maxHeldLines) }
            return
        }
        flushHeldLocked()
        waiting.append(raw)
        if waiting.count >= Self.linesPerEntry || Date().timeIntervalSince(lastWrite) >= Self.longestWait {
            flushWaitingLocked()
        }
    }

    private func flushHeldLocked() {
        guard !held.isEmpty else { return }
        let chunk = held.joined(separator: "\n")
        held.removeAll(keepingCapacity: true)
        writeCommandLocked()
        writer.write(.info, .output, "tool.output", chunk, values)
    }

    private func flushWaitingLocked() {
        lastWrite = Date()
        guard !waiting.isEmpty else { return }
        let chunk = waiting.joined(separator: "\n")
        waiting.removeAll(keepingCapacity: true)
        writeCommandLocked()
        writer.write(.info, .output, "tool.output", chunk, values)
    }

    private func writeCommandLocked() {
        guard !commandWritten else { return }
        commandWritten = true
        writer.write(.info, .command, "tool.started", ([tool] + arguments.map(Self.quoted)).joined(separator: " "), values)
    }

    private static func isProgressLine(_ line: String) -> Bool {
        (line.contains("frame=") && line.contains("fps="))
            || (line.contains("size=") && line.contains("time=") && line.contains("speed="))
    }

    private func seconds() -> String { String(format: "%.1f s", Date().timeIntervalSince(started)) }

    /// Quoted so it can be pasted into a shell. It is only ever shown, never run from here.
    static func quoted(_ argument: String) -> String {
        let plain = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: "-_./:=,+@%"))
        if !argument.isEmpty && argument.unicodeScalars.allSatisfy({ plain.contains($0) }) { return argument }
        return "'" + argument.replacingOccurrences(of: "'", with: "'\\''") + "'"
    }
}
