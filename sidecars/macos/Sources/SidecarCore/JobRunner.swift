import CryptoKit
import Foundation
import os

/// A line of FFmpeg's `-progress pipe:1` protocol, reduced to the one number the menu shows.
///
/// Every field arrives as `key=value`, one per line, and a block ends with `progress=continue`
/// or `progress=end`. Only the encoded time is read; the server owns the frame arithmetic.
public enum FfmpegProgressLine {
    /// Seconds of output produced so far, when the line carries it.
    public static func encodedSeconds(_ line: String) -> Double? {
        let trimmed = line.trimmingCharacters(in: .whitespaces)
        // out_time_us is microseconds. out_time_ms is, despite its name, also microseconds in
        // every FFmpeg that prints it; both are read the same way so a build that drops one
        // still reports progress.
        for key in ["out_time_us=", "out_time_ms="] where trimmed.hasPrefix(key) {
            guard let micro = Double(trimmed.dropFirst(key.count)), micro >= 0 else { return nil }
            return micro / 1_000_000
        }
        return nil
    }
}

/// Runs the transcode itself, so the job flow can be tested with a runner that merely writes a
/// file. Cancellation of the calling task must stop the process: a lease that is lost or a
/// pairing that is forgotten must not leave an encode running for nobody.
public protocol TranscodeRunner: Sendable {
    func run(
        _ executable: URL,
        _ arguments: [String],
        progress: @escaping @Sendable (Double) -> Void
    ) async throws -> (exitCode: Int32, stderr: String)

    func run(
        _ executable: URL,
        _ arguments: [String],
        sizeBudget: OutputSizeBudget?,
        progress: @escaping @Sendable (Double) -> Void
    ) async throws -> (exitCode: Int32, stderr: String)
}

public struct OutputSizeBudget: Sendable, Equatable {
    public let output: URL
    public let maxBytes: Int64
    public init(output: URL, maxBytes: Int64) { self.output = output; self.maxBytes = maxBytes }
}

public struct OutputSizeExceeded: Error, Sendable, Equatable {
    public let observedBytes: Int64
    public let maxBytes: Int64
}

public extension TranscodeRunner {
    func run(
        _ executable: URL, _ arguments: [String], sizeBudget: OutputSizeBudget?,
        progress: @escaping @Sendable (Double) -> Void
    ) async throws -> (exitCode: Int32, stderr: String) {
        try await run(executable, arguments, progress: progress)
    }
}

public struct ProcessTranscodeRunner: TranscodeRunner {
    public init() {}

    /// How long the pipes are given to hand over their last bytes once the process itself has
    /// gone. Reached only when something other than the child still holds a write end; ordinarily
    /// both reach end-of-file within a scheduling tick of the exit.
    static let drainGrace: TimeInterval = 2

    /// Process and its pipes are thread-safe Foundation objects that the compiler cannot see as
    /// such; the box lets the cancellation handler reach the process to terminate it, and holds
    /// the one question — is this run answered yet — that several callbacks race to decide.
    ///
    /// The answer is given when the process has exited *and* either both pipes have reached
    /// end-of-file or the grace has run out. The exit is the authority. Waiting for the pipes
    /// instead is what wedged a Mac in "Measuring" for thirty-six minutes with no FFmpeg running
    /// at all, its lease renewing perfectly underneath it, because a descriptor for the stdout
    /// pipe had left with some other child and end-of-file was never coming.
    private final class RunningProcess: @unchecked Sendable {
        typealias Answer = (Result<(exitCode: Int32, stderr: String), Error>) -> Void

        let process = Process()
        let stdout = Pipe()
        let stderr = Pipe()

        private let gate = NSLock()
        private var tail = Data()
        private var partialLine = ""
        private var openPipes = 2
        private var exitStatus: Int32?
        private var graceElapsed = false
        private var answer: Answer?
        private var answered = false

        /// Splits FFmpeg's `-progress` stream into lines across reads, since a read boundary falls
        /// wherever the pipe happens to fill.
        func progressSeconds(in data: Data) -> [Double] {
            gate.lock()
            partialLine += String(decoding: data, as: UTF8.self)
            var seconds: [Double] = []
            while let newline = partialLine.firstIndex(of: "\n") {
                let line = String(partialLine[partialLine.startIndex..<newline])
                partialLine = String(partialLine[partialLine.index(after: newline)...])
                if let value = FfmpegProgressLine.encodedSeconds(line) { seconds.append(value) }
            }
            // A `-progress` line is a short `key=value`. Anything that arrives with no newline at
            // all is not that, and must not be allowed to grow for the length of an encode.
            if partialLine.count > 64 * 1024 { partialLine = "" }
            gate.unlock()
            return seconds
        }

        /// Keeps the end of FFmpeg's diagnostics. The whole of it runs to megabytes on a long
        /// encode, and only the end of it ever says why one failed.
        func keep(_ data: Data) {
            gate.lock()
            tail.append(data)
            if tail.count > 64 * 1024 { tail.removeFirst(tail.count - 64 * 1024) }
            gate.unlock()
        }

        /// Everything kept, for the job's log.
        func kept() -> String {
            gate.lock(); defer { gate.unlock() }
            return String(decoding: tail, as: UTF8.self)
        }

        func pipeReachedEnd() {
            gate.lock(); openPipes -= 1; gate.unlock()
            answerIfReady()
        }

        func exited(_ status: Int32) {
            gate.lock(); exitStatus = status; gate.unlock()
            answerIfReady()
        }

        func graceRanOut() {
            gate.lock(); graceElapsed = true; gate.unlock()
            answerIfReady()
        }

        func waitFor(_ answer: @escaping Answer) {
            gate.lock(); self.answer = answer; gate.unlock()
            answerIfReady()
        }

        /// Lets go of the pipes when there will be no process to read from. Without this a
        /// command that would not launch leaves two readability handlers holding this object,
        /// and its four descriptors, for the life of the app.
        func abandon() {
            stdout.fileHandleForReading.readabilityHandler = nil
            stderr.fileHandleForReading.readabilityHandler = nil
        }

        private func answerIfReady() {
            gate.lock()
            guard !answered, let status = exitStatus, let answer,
                  openPipes == 0 || graceElapsed
            else { gate.unlock(); return }
            answered = true
            self.answer = nil
            let text = String(decoding: tail.suffix(4_096), as: UTF8.self)
            gate.unlock()

            stdout.fileHandleForReading.readabilityHandler = nil
            stderr.fileHandleForReading.readabilityHandler = nil
            answer(.success((status, text)))
        }
    }

    public func run(
        _ executable: URL,
        _ arguments: [String],
        progress: @escaping @Sendable (Double) -> Void
    ) async throws -> (exitCode: Int32, stderr: String) {
        try await run(executable, arguments, sizeBudget: nil, progress: progress)
    }

    public func run(
        _ executable: URL,
        _ arguments: [String],
        sizeBudget: OutputSizeBudget?,
        progress: @escaping @Sendable (Double) -> Void
    ) async throws -> (exitCode: Int32, stderr: String) {
        let running = RunningProcess()
        running.process.executableURL = executable
        running.process.arguments = arguments
        running.process.standardOutput = running.stdout
        running.process.standardError = running.stderr
        running.stdout.sealFromOtherChildren()
        running.stderr.sealFromOtherChildren()

        let record = ToolRunRecord.begin(executable, arguments)

        // Read as it arrives rather than to end-of-file, so neither pipe can decide when the job
        // is over.
        running.stdout.fileHandleForReading.readabilityHandler = { handle in
            let data = handle.availableData
            guard !data.isEmpty else {
                handle.readabilityHandler = nil
                running.pipeReachedEnd()
                return
            }
            for seconds in running.progressSeconds(in: data) { progress(seconds) }
        }
        running.stderr.fileHandleForReading.readabilityHandler = { handle in
            let data = handle.availableData
            guard !data.isEmpty else {
                handle.readabilityHandler = nil
                running.pipeReachedEnd()
                return
            }
            running.keep(data)
            record?.appendOutput(data)
        }

        // Set before the process starts: a command that fails immediately can be gone before
        // there is anything listening for it.
        running.process.terminationHandler = { process in
            running.exited(process.terminationStatus)
            // The pipes are given a moment to hand over what they still hold, because the tail of
            // stderr is the only account of why an encode failed. They are not given a veto.
            DispatchQueue.global().asyncAfter(deadline: .now() + Self.drainGrace) {
                running.graceRanOut()
            }
        }

        do {
            try running.process.run()
        } catch {
            running.abandon()
            record?.completed(-1, output: error.localizedDescription)
            throw error
        }

        let budgetWatch: Task<Int64?, Never>? = sizeBudget.map { budget in
            Task {
                while !Task.isCancelled {
                    try? await Task.sleep(for: .seconds(2))
                    if Task.isCancelled { return nil }
                    guard running.process.isRunning,
                          let number = try? FileManager.default.attributesOfItem(atPath: budget.output.path)[.size] as? NSNumber,
                          number.int64Value > budget.maxBytes else { continue }
                    running.process.terminate()
                    return number.int64Value
                }
                return nil
            }
        }
        defer { budgetWatch?.cancel() }
        let result = try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { continuation in
                running.waitFor { continuation.resume(with: $0) }
            }
        } onCancel: {
            running.process.terminate()
        }
        if Task.isCancelled { record?.stopped() } else { record?.completed(result.exitCode, output: running.kept()) }
        budgetWatch?.cancel()
        if let observed = await budgetWatch?.value, let sizeBudget {
            throw OutputSizeExceeded(observedBytes: observed, maxBytes: sizeBudget.maxBytes)
        }
        return result
    }
}

/// How one assignment ended, in terms the menu can show and a log can keep.
public enum JobOutcome: Sendable, Equatable {
    /// What the job's log says about an ending other than a delivery.
    var logLine: (JobLogLevel, String)? {
        switch self {
        case .delivered: return nil
        case let .capacityBlocked(_, reason): return (.info, "Handed back for lack of room on this Mac: \(reason)")
        case let .failed(_, reason): return (.error, reason)
        case let .released(_, reason): return (.warning, "Handed back to the server: \(reason)")
        case let .unconfirmed(_, reason): return (.warning, "Handing the job back could not be confirmed: \(reason)")
        case let .leaseLost(_, reason): return (.warning, "This Mac no longer holds the job: \(reason)")
        }
    }

    /// The candidate reached the server intact. Verification there decides what it is worth.
    case delivered(jobId: Int, bytes: Int64?)

    /// Capacity refusal was acknowledged before media work; check-ins continue during backoff.
    case capacityBlocked(jobId: Int, reason: String)

    /// The server accepted a terminal failure for this attempt; it will not requeue it.
    case failed(jobId: Int, reason: String)

    /// The job was handed back for the server to reassign, with the reason it could not be done.
    case released(jobId: Int, reason: String)

    /// The hand-back could not be confirmed; a shutdown must wait rather than assume the lease ended.
    case unconfirmed(jobId: Int, reason: String)

    /// The lease lapsed or was refused mid-job; the server has already moved on.
    case leaseLost(jobId: Int, reason: String)
}

/// What is happening inside a running job, for the menu.
///
/// The two transfer stages carry byte counts because they are the ones that can take a long time
/// with nothing else to show: a multi-gigabyte source over a home network looks identical to a
/// stalled one unless the bytes are counted. A total of zero means it is not known yet, which is
/// true for the moment before the first range comes back and for a server that answers with the
/// whole file and no range header.
public enum NativeWorkStage: String, Sendable, Equatable {
    case fetchingSource = "FetchingSource", encoding = "Encoding", measuring = "Measuring", delivering = "Delivering"
    public var summary: String {
        switch self {
        case .fetchingSource: return "Receiving"
        case .encoding: return "Encoding"
        case .measuring: return "Measuring"
        case .delivering: return "Sending"
        }
    }
}

public enum JobProgress: Sendable, Equatable {
    /// The shared engine reports this stage without a transfer count or encoded-time measurement.
    case stageOnly(NativeWorkStage)
    case fetchingSource(received: Int64, total: Int64)
    case encoding(encodedSeconds: Double)
    case measuring
    case delivering(sent: Int64, total: Int64)
}

public extension JobProgress {
    /// One word for the stage, for the menu's header line.
    var summary: String {
        switch self {
        case let .stageOnly(stage): return stage.summary
        case .fetchingSource: return "Receiving"
        case .encoding: return "Encoding"
        case .measuring: return "Measuring"
        case .delivering: return "Sending"
        }
    }

    /// Bytes moved so far, for the stages that move any.
    var transferredBytes: Int64? {
        switch self {
        case let .fetchingSource(received, _): return received
        case let .delivering(sent, _): return sent
        case .encoding, .measuring, .stageOnly: return nil
        }
    }

    /// Whether two reports describe the same stage, ignoring how far through it they are.
    func isSameStage(as other: JobProgress) -> Bool {
        switch (self, other) {
        case let (.stageOnly(first), .stageOnly(second)): return first == second
        case (.fetchingSource, .fetchingSource), (.encoding, .encoding),
             (.measuring, .measuring), (.delivering, .delivering):
            return true
        default:
            return false
        }
    }
}

/// The most recent progress, shared between the ffmpeg reader and the renewal loop. A lock
/// rather than an actor because the reader is a synchronous callback on ffmpeg's pipe.
final class LatestProgress: @unchecked Sendable {
    private let lock = NSLock()
    private var value: JobProgress

    init(_ initial: JobProgress) { value = initial }

    func set(_ progress: JobProgress) {
        lock.lock(); defer { lock.unlock() }
        value = progress
    }

    func get() -> JobProgress {
        lock.lock(); defer { lock.unlock() }
        return value
    }
}

private enum LeaseOperation<T: Sendable>: Sendable {
    case completed(T)
    case renewalStopped
}

/// Executes assignments, so the session can be driven in tests without an ffmpeg or a server.
///
/// `preview` carries an occasional JPEG of the frame being encoded. It is separate from `progress`
/// so the stage enum stays small and cheap to compare: previews arrive rarely and are worth
/// several kilobytes each, while progress arrives many times a second.
public protocol WorkExecutor: Sendable {
    func execute(
        _ assignment: Assignment,
        pairing: StoredPairing,
        progress: @escaping @Sendable (JobProgress) -> Void,
        preview: @escaping @Sendable (Data) -> Void,
        storage: @escaping @Sendable (WorkStorage) -> Void
    ) async -> JobOutcome
}

/// Takes one assignment from claim to delivery.
///
/// The order is chosen for what each step protects. The command is validated before a byte is
/// fetched, so nothing this machine will not run is ever downloaded for. The source is hashed on
/// arrival and compared to the server's hash, so a corrupt transfer is never encoded and passed
/// off as a candidate. The lease is renewed throughout, and losing it cancels the encode rather
/// than finishing work the server has already given to someone else. Everything lives under one
/// scratch directory per lease and is removed on every exit path, so a failed job leaves nothing
/// behind but a line in the log.
public struct JobRunner: WorkExecutor {
    private let client: SidecarClient
    private let nativeRunner: NativeQualityJobRunner?
    private let ffmpeg: URL?
    private let ffprobe: URL?
    private let leaseLifetime: TimeInterval
    private let runner: TranscodeRunner
    private let leadProbe: CommandRunner
    private let hash: @Sendable (URL) throws -> String
    private let scratchRoot: URL
    private let chunkBytes: Int64
    private let previewSampler: FramePreviewSampler?
    private let wantsPreviews: @Sendable () -> Bool
    /// A thread-safe box rather than a closure, and deliberately so.
    ///
    /// These are read here, on a background task, while the settings themselves live on the main
    /// actor for the options panel to observe. A closure invites bridging that with
    /// `MainActor.assumeIsolated`, which traps rather than blocks; that shipped in 0.1.5 and
    /// crashed the app the moment a job was claimed. A box cannot be misused that way.
    ///
    /// Read per job, so changing a setting takes effect on the next job without a restart.
    private let makeRamDisk: @Sendable (Int64) -> RamDisk?
    private let memoryBudget: MemoryWorkBudget
    private let availableMemory: @Sendable () -> Int64?
    private let settings: SettingsSnapshot
    private let availableScratchBytes: @Sendable (URL) -> Int64?
    private let sleep: @Sendable (TimeInterval) async throws -> Void
    /// Read on each lease renewal, so the load shown beside a running job is current rather than
    /// up to a check-in interval old. Its own sampler: see `MachineLoadSampler`.
    private let load: MachineLoadSampler
    /// When the server last extended each running job's lease. It outlasts a stage, so a new one does not
    /// start the count again. Only a renewal extends a lease; no other answer does.
    private let lastRenewed = OSAllocatedUnfairLock(initialState: [String: Date]())

    public init(
        client: SidecarClient = SidecarClient(),
        ffmpeg: URL? = CapabilityProber.bundledFfmpeg(),
        ffprobe: URL? = CapabilityProber.bundledFfprobe(),
        runner: TranscodeRunner = ProcessTranscodeRunner(),
        leadProbe: CommandRunner = ProcessCommandRunner(),
        scratchRoot: URL = JobRunner.defaultScratchRoot(),
        capabilityScratchRoot: URL = CapabilityProber.defaultScratchDirectory(),
        legacyScratchRoots: [URL] = [FileManager.default.temporaryDirectory],
        chunkBytes: Int64 = JobRunner.defaultChunkBytes,
        previewSampler: FramePreviewSampler? = CapabilityProber.bundledFfmpeg().map { FramePreviewSampler(ffmpeg: $0) },
        wantsPreviews: @escaping @Sendable () -> Bool = { false },
        load: MachineLoadSampler = MachineLoadSampler(),
        settings: SettingsSnapshot = SettingsSnapshot(
            workLocation: .applicationSupport,
            memoryBudgetBytes: WorkLocationPolicy.defaultBudget(
                physicalBytes: Int64(ProcessInfo.processInfo.physicalMemory))),
        memoryBudget: MemoryWorkBudget = .shared,
        availableMemory: @escaping @Sendable () -> Int64? = MacMemoryAvailability.read,
        makeRamDisk: @escaping @Sendable (Int64) -> RamDisk? = RamDisk.create,
        availableScratchBytes: @escaping @Sendable (URL) -> Int64? = JobRunner.availableScratchBytes,
        nativeTools: NativeQualityTools? = NativeQualityTools.bundled(),
        nativeHelper: (any NativeQualityExchanging)? = nil,
        nativeRuntime: NativeWorkRuntime = .shared,
        nativeRamFactory: NativeRamDiskFactory = NativeRamDiskFactory(),
        nativeMountParent: URL? = nil,
        nativeWorkspace: (@Sendable (URL, NativeScratchScope) -> NativeDiskCapacity?)? = nil,
        leaseLifetime: TimeInterval = JobRunner.defaultLeaseLifetime,
        hash: (@Sendable (URL) throws -> String)? = nil,
        sleep: @escaping @Sendable (TimeInterval) async throws -> Void = { seconds in
            try await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
        }
    ) {
        self.client = client
        self.nativeRunner = nativeTools.map {
            NativeQualityJobRunner(client: client, tools: $0, helper: nativeHelper, scratchRoot: scratchRoot,
                capabilityScratchRoot: capabilityScratchRoot, legacyScratchRoots: legacyScratchRoots,
                settings: settings, memoryBudget: memoryBudget, runtime: nativeRuntime, availableMemory: availableMemory,
                workspace: nativeWorkspace, ramFactory: nativeRamFactory, mountParent: nativeMountParent, availableScratch: availableScratchBytes)
        }
        self.ffmpeg = ffmpeg
        self.ffprobe = ffprobe
        self.leaseLifetime = leaseLifetime
        self.hash = hash ?? Self.sha256(of:)
        self.runner = runner
        self.leadProbe = leadProbe
        self.scratchRoot = scratchRoot
        self.chunkBytes = max(1, chunkBytes)
        self.previewSampler = previewSampler
        self.wantsPreviews = wantsPreviews
        self.settings = settings
        self.memoryBudget = memoryBudget
        self.availableMemory = availableMemory
        self.makeRamDisk = makeRamDisk
        self.availableScratchBytes = availableScratchBytes
        self.sleep = sleep
        self.load = load
    }

    /// Scratch under the app's own support directory rather than a shared temp location, so a
    /// multi-gigabyte source is somewhere an operator can find, and never in anyone else's way.
    public static func defaultScratchRoot() -> URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.temporaryDirectory
        return base.appendingPathComponent("OptimisarrSidecar/work", isDirectory: true)
    }

    /// Capacity of the volume that will actually hold work. The app-support path may not exist on
    /// first launch, so walk to its nearest existing ancestor rather than reporting zero from a
    /// URL whose volume metadata cannot yet be read.
    public static func availableScratchBytes(at directory: URL) -> Int64? {
        var existing = directory
        while !FileManager.default.fileExists(atPath: existing.path) {
            let parent = existing.deletingLastPathComponent()
            guard parent != existing else { return nil }
            existing = parent
        }
        // HFS RAM volumes can report zero for the purgeable-space-aware API even while
        // statfs reports writable space. Keep that estimate for APFS, but never let it hide
        // free blocks on a RAM disk or another filesystem without purgeable-space support.
        let important = try? existing.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey])
        let filesystem = try? FileManager.default.attributesOfFileSystem(forPath: existing.path)
        let free = (filesystem?[.systemFreeSize] as? NSNumber)?.int64Value
        return [important?.volumeAvailableCapacityForImportantUsage, free]
            .compactMap { $0 }.filter { $0 >= 0 }.max()
    }

    /// How often new log lines go to the server, so a job can be followed as it runs.
    static let logInterval: TimeInterval = 3

    public func execute(
        _ assignment: Assignment,
        pairing: StoredPairing,
        progress: @escaping @Sendable (JobProgress) -> Void,
        preview: @escaping @Sendable (Data) -> Void = { _ in },
        storage: @escaping @Sendable (WorkStorage) -> Void = { _ in }
    ) async -> JobOutcome {
        lastRenewed.withLock { $0[assignment.leaseId] = Date() }
        defer { lastRenewed.withLock { $0[assignment.leaseId] = nil } }
        let log = client.log.open(leaseId: assignment.leaseId, credential: pairing.credential)
        let client = self.client
        let sending = Task {
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: UInt64(Self.logInterval * 1_000_000_000))
                if Task.isCancelled { break }
                await client.sendLog(serverAddress: pairing.serverAddress, credential: pairing.credential,
                                     limit: 10, leaseId: assignment.leaseId)
            }
        }
        let outcome = await JobLog.recording(to: log) {
            let outcome = await executeJob(assignment, pairing: pairing, progress: progress, preview: preview, storage: storage)
            if let (level, text) = outcome.logLine { JobLog.say("stopped", text, level: level) }
            return outcome
        }
        log.close()
        sending.cancel()
        _ = await sending.value
        // What is left goes now if the server is there, and at a later check-in if it is not.
        await client.sendLog(serverAddress: pairing.serverAddress, credential: pairing.credential,
                             limit: Self.logInterval, leaseId: assignment.leaseId)
        return outcome
    }

    private func executeJob(
        _ assignment: Assignment,
        pairing: StoredPairing,
        progress: @escaping @Sendable (JobProgress) -> Void,
        preview: @escaping @Sendable (Data) -> Void = { _ in },
        storage: @escaping @Sendable (WorkStorage) -> Void = { _ in }
    ) async -> JobOutcome {
        if assignment.nativeQuality != nil {
            guard let nativeRunner else {
                return await release(assignment, pairing: pairing, reason: "This installation has no shared native audio/image helper.")
            }
            return await nativeRunner.execute(assignment, pairing: pairing, progress: progress, preview: preview, storage: storage)
        }
        // Where this job works, which the operator may have moved to another volume or to memory.
        // A RAM disk is made per job and sized to it, so an idle sidecar holds no memory at all,
        // and a job too large for the memory budget quietly runs on disk instead of being lost.
        let size = assignment.sourceBytes.addingReportingOverflow(assignment.sourceBytes / 2)
        guard assignment.sourceBytes > 0, !size.overflow else {
            return await release(assignment, pairing: pairing, reason: "The assignment named an invalid source size.")
        }
        let snapshot = settings.current
        let preference = snapshot.workLocation
        var root = scratchRoot
        var ramDisk: RamDisk?
        var reservation: UUID?
        var fallback: String?
        switch preference {
        case .applicationSupport: break
        case let .folder(folder): root = folder
        case .memory:
            if let plan = MemoryWorkPlan.make(sourceBytes: assignment.sourceBytes,
                                              maximumCandidateBytes: assignment.maxCandidateBytes) {
                if let token = memoryBudget.reserve(nativeBytes: 0, ramBytes: plan.allocatedBytes,
                    ramLimit: snapshot.memoryBudgetBytes, availableMemory: availableMemory()) {
                    reservation = token
                    if let disk = makeRamDisk(plan.workingBytes) {
                        ramDisk = disk
                        root = disk.mountPoint
                    } else {
                        memoryBudget.release(token)
                        reservation = nil
                        fallback = "The Mac could not create a RAM disk, so this job uses disk."
                    }
                } else {
                    fallback = "This job needs \(ByteCountFormatter.string(fromByteCount: plan.allocatedBytes, countStyle: .memory)) of RAM storage. The shared budget or current available memory is too small, unknown or in use by other jobs."
                }
            } else {
                fallback = "The candidate has no safe size limit, so this job uses disk."
            }
        }
        let location = WorkStorage(inMemory: ramDisk != nil, path: root.path, fallbackReason: fallback)
        storage(location)
        SidecarLog.storage.info("Job \(assignment.jobId): \(location.summary, privacy: .public). \(fallback ?? root.path, privacy: .public)")
        JobLog.say("start", "Started on this Mac with \(assignment.encoder). \(location.summary)." + (fallback.map { " \($0)" } ?? ""))
        SidecarLog.job.info("""
            Job \(assignment.jobId) starting: encoder \(assignment.encoder, privacy: .public), \
            source \(assignment.sourceBytes) bytes, working in \(root.path, privacy: .public)
            """)

        let scratch = root.appendingPathComponent("lease-\(assignment.leaseId)", isDirectory: true)
        defer {
            try? FileManager.default.removeItem(at: scratch)
            // Before anything else can go wrong: a RAM disk that outlives its job holds real
            // memory until the Mac reboots, and nothing on screen would say so.
            if let ramDisk, !ramDisk.destroy() {
                // The memory is still allocated. Keeping its reservation prevents later jobs
                // from spending it again until the process exits and startup cleanup runs.
                SidecarLog.storage.error("RAM disk ejection failed; keeping its memory reservation")
            } else if let reservation {
                memoryBudget.release(reservation)
            }
        }

        do {
            let outcome = try await run(
                assignment, pairing: pairing, scratch: scratch, progress: progress, preview: preview)
            SidecarLog.job.info("Job \(assignment.jobId) finished: \(String(describing: outcome), privacy: .public)")
            return outcome
        } catch let error as SidecarError {
            switch error {
            case let .leaseLost(reason):
                return .leaseLost(jobId: assignment.jobId, reason: reason)
            case .credentialRejected:
                return .leaseLost(jobId: assignment.jobId, reason: "This worker's credential was rejected.")
            case let .storageFull(reason):
                return await release(assignment, pairing: pairing, reason: reason, capacityUnavailable: true)
            default:
                return await release(assignment, pairing: pairing, reason: Self.describe(error))
            }
        } catch is CancellationError {
            return await release(assignment, pairing: pairing, reason: "The job was cancelled on this machine.")
        } catch {
            return await release(assignment, pairing: pairing, reason: error.localizedDescription)
        }
    }

    /// Bytes per chunk of a resumable upload. Large enough that a film is a few dozen requests,
    /// small enough that a dropped connection loses a minute, not an hour.
    public static let defaultChunkBytes: Int64 = 64 * 1024 * 1024

    /// How many times a chunk may fail before the delivery is given up.
    static let maxChunkFailures = 20

    /// How often the server may send this Mac back to ask for its place without holding more than it ever did.
    static let maxUploadStalls = 3

    /// Bounded retry count for HTTP 507 storage-full responses before handing the lease back via
    /// `/capacity-unavailable` so partial staging is released and concurrent uploads cannot deadlock.
    static let maxStorageFullFailures = 5

    /// Source ranges use the same bounded retry budget as candidate chunks. A transient network
    /// failure keeps the complete ranges already on disk; an exhausted budget hands the lease
    /// back instead of retrying forever.
    static let maxSourceFailures = 20

    private func fetchSource(
        _ assignment: Assignment, pairing: StoredPairing, destination: URL,
        progress: @escaping @Sendable (Int64, Int64) -> Void
    ) async throws -> String {
        var failures = 0
        while true {
            try Task.checkCancellation()
            do {
                return try await client.fetchSource(
                    serverAddress: pairing.serverAddress, credential: pairing.credential,
                    leaseId: assignment.leaseId, to: destination, progress: progress)
            } catch let problem as SidecarError where problem.mayPass {
                failures += 1
                guard failures <= Self.maxSourceFailures else {
                    throw SidecarError.transferFailed(reason: "The source download failed \(failures) times.")
                }
                try await sleep(min(30, Double(failures) * 2))
            }
        }
    }

    /// How long the server holds a job for a worker that has gone quiet. Mirrors `WorkerLease.Duration`.
    public static let defaultLeaseLifetime: TimeInterval = 5 * 60

    /// When the server takes the job back by itself, unless the lease is renewed before then.
    private func lapses(_ assignment: Assignment) -> Date {
        (lastRenewed.withLock { $0[assignment.leaseId] } ?? Date()).addingTimeInterval(leaseLifetime)
    }

    /// Runs a potentially long stage beside the lease heartbeat. Whichever finishes first stops
    /// the other: a completed stage no longer needs its renewal loop, while a refused renewal
    /// cancels the transfer or process immediately so this Mac does no more work under a dead
    /// lease. This wraps fetching, encoding, measuring, and delivery — not only ffmpeg.
    private func whileRenewingLease<T: Sendable>(
        _ assignment: Assignment,
        pairing: StoredPairing,
        progress: @escaping @Sendable () -> JobProgress,
        operation: @escaping @Sendable () async throws -> T
    ) async throws -> T {
        let load = self.load
        return try await withThrowingTaskGroup(of: LeaseOperation<T>.self) { group in
            group.addTask { .completed(try await operation()) }
            group.addTask {
                let interval = min(15, max(5, Double(assignment.renewWithinSeconds) / 2))
                var outOfTouch = false
                while !Task.isCancelled {
                    try await sleep(interval)
                    do {
                        try await client.renew(
                            serverAddress: pairing.serverAddress, credential: pairing.credential,
                            leaseId: assignment.leaseId, progress: progress(), load: load.sample())
                        lastRenewed.withLock { $0[assignment.leaseId] = Date() }
                        if outOfTouch { JobLog.say("connection", "Back in touch with the server") }
                        outOfTouch = false
                        continue
                    } catch let problem as SidecarError where problem.endsTheLease {
                        // The server has said this job is not this worker's. Thrown rather than
                        // returned, so the job ends as a lost lease and not as something this
                        // machine chose to hand back.
                        throw problem
                    } catch {
                        // Every other reason is the same reason: a renewal that did not happen.
                        // What stopped it says nothing about whether the lease survives; only how
                        // long it has been since one landed does.
                        if Task.isCancelled { break }
                        if !outOfTouch {
                            let reason = (error as? SidecarError).map(Self.describe) ?? error.localizedDescription
                            JobLog.say("connection", "Lost touch with the server. Carrying on for up to \(Self.duration(leaseLifetime)): \(reason)", level: .warning)
                        }
                        outOfTouch = true
                    }

                    // The lease is only really gone when the server says so, or when it has lasted as
                    // long as it can without a renewal. `renewWithinSeconds` is only how often the
                    // server wants to hear from this Mac: giving up then threw away every encode that
                    // was running whenever the server took longer than that to restart.
                    guard Date() < lapses(assignment) else {
                        throw SidecarError.leaseLost(reason: """
                            The lease could not be renewed for \(Int(leaseLifetime)) seconds, \
                            which is as long as the server holds a job for.
                            """)
                    }
                }
                return .renewalStopped
            }

            defer { group.cancelAll() }
            guard let first = try await group.next() else { throw CancellationError() }
            switch first {
            case let .completed(value): return value
            case .renewalStopped: throw CancellationError()
            }
        }
    }

    /// Asks for an answer the job cannot go on without, again and again while the server is away.
    /// For use under the lease heartbeat, which ends the wait once the server has been away for as
    /// long as it holds a job. The count ends a request that keeps failing while renewals succeed.
    private func persisting<T: Sendable>(_ request: @Sendable () async throws -> T) async throws -> T {
        var failures = 0
        while true {
            try Task.checkCancellation()
            do {
                return try await request()
            } catch let problem as SidecarError where problem.mayPass {
                failures += 1
                guard failures <= Self.maxChunkFailures else { throw problem }
                try await sleep(min(30, Double(failures) * 2))
            }
        }
    }

    /// Delivers the candidate in chunks the server confirms, resuming from whatever it holds
    /// after a failure.
    private func deliver(
        _ assignment: Assignment, pairing: StoredPairing, candidate: URL,
        sourceSha256: String, candidateSha256: String,
        progress: @escaping @Sendable (Int64, Int64) -> Void
    ) async throws -> DeliveryReceipt {
        var offset = try await persisting {
            try await client.uploadOffset(
                serverAddress: pairing.serverAddress, credential: pairing.credential, leaseId: assignment.leaseId)
        }

        let size = (try? FileManager.default.attributesOfItem(atPath: candidate.path)[.size] as? NSNumber)?.int64Value ?? 0
        let handle = try FileHandle(forReadingFrom: candidate)
        defer { try? handle.close() }

        var failures = 0
        var storageFailures = 0
        var furthest = offset
        var stalls = 0
        while offset < size {
            try Task.checkCancellation()
            try handle.seek(toOffset: UInt64(offset))
            let length = Int(min(chunkBytes, size - offset))
            guard let chunk = try handle.read(upToCount: length), !chunk.isEmpty else {
                throw SidecarError.transferFailed(reason: "The candidate could not be read at offset \(offset).")
            }
            do {
                offset = try await client.uploadChunk(
                    serverAddress: pairing.serverAddress, credential: pairing.credential,
                    leaseId: assignment.leaseId, offset: offset, chunk: chunk)
                storageFailures = 0
                progress(offset, size)
            } catch let SidecarError.uploadMoved(reason) {
                // The server is the authority on what arrived; carry on from its number.
                offset = try await persisting {
                    try await client.uploadOffset(
                        serverAddress: pairing.serverAddress, credential: pairing.credential, leaseId: assignment.leaseId)
                }
                stalls = offset > furthest ? 0 : stalls + 1
                furthest = max(furthest, offset)
                guard stalls < Self.maxUploadStalls else {
                    throw SidecarError.deliveryRefused(reason: "The server keeps refusing the next part of the finished file. \(reason)")
                }
                if stalls > 0 { try await sleep(Double(stalls) * 2) }
            } catch let SidecarError.storageFull(reason) {
                storageFailures += 1
                guard storageFailures < Self.maxStorageFullFailures else {
                    throw SidecarError.storageFull(reason: reason)
                }
                try await sleep(min(30, Double(storageFailures) * 2))
                if let held = try? await client.uploadOffset(
                    serverAddress: pairing.serverAddress, credential: pairing.credential,
                    leaseId: assignment.leaseId) {
                    offset = held
                }
            } catch let problem as SidecarError where problem.endsTheLease || problem.isRefusal {
                throw problem
            } catch {
                // Anything that is not the server saying this lease is finished with. It used to
                // be only `transferFailed`, so a 502 from a proxy in front of a restarting
                // container arrived as `unexpectedResponse`, went uncaught, and threw away a
                // complete encode that had already been measured and accepted. Delivery is
                // resumable — the server says how much it holds — so a blink costs a pause.
                failures += 1
                guard failures <= Self.maxChunkFailures else {
                    throw SidecarError.transferFailed(reason: "The candidate upload failed \(failures) times.")
                }
                try await sleep(min(30, Double(failures) * 2))
                // Asked again rather than assumed: the server is the authority on what arrived,
                // and starting from the wrong number sends gigabytes twice or leaves a hole.
                if let held = try? await client.uploadOffset(
                    serverAddress: pairing.serverAddress, credential: pairing.credential,
                    leaseId: assignment.leaseId) {
                    offset = held
                }
            }
        }

        // The last call of the whole job, and the one worth repeating most: every byte is already
        // on the server and only the word that says so is missing.
        storageFailures = 0
        while true {
            try Task.checkCancellation()
            do {
                return try await client.completeUpload(
                    serverAddress: pairing.serverAddress, credential: pairing.credential,
                    leaseId: assignment.leaseId, sourceSha256: sourceSha256, candidateSha256: candidateSha256)
            } catch let SidecarError.storageFull(reason) {
                storageFailures += 1
                guard storageFailures < Self.maxStorageFullFailures else {
                    throw SidecarError.storageFull(reason: reason)
                }
                try await sleep(min(30, Double(storageFailures) * 2))
            } catch let problem as SidecarError where problem.endsTheLease || problem.isRefusal {
                throw problem
            } catch {
                failures += 1
                guard failures <= Self.maxChunkFailures else { throw error }
                try await sleep(min(30, Double(failures) * 2))
            }
        }
    }

    /// What a completed search left behind: the encode to run, or why there is none.
    private enum SearchOutcome {
        case settled(AssignmentCommand)
        case failed(reason: String)
    }

    /// Measures each candidate the server asks for, until it stops asking.
    ///
    /// <br>Bounded by the server: it sends at most four candidates and then names one. This loop
    /// ends when it is told to, or when a measurement cannot be made — in which case the job goes
    /// back rather than being encoded at a quality nobody chose. Encoding at the assignment's
    /// baseline instead would silently discard the search and produce a file the library did not
    /// ask for.
    private func runSearch(
        _ first: AdaptiveSearchStep,
        _ assignment: Assignment,
        pairing: StoredPairing,
        ffmpeg: URL,
        source: URL,
        scratch: URL,
        latest: LatestProgress,
        progress: @escaping @Sendable (JobProgress) -> Void,
        preview: @escaping @Sendable (Data) -> Void
    ) async throws -> SearchOutcome {
        var step = first
        // The server bounds its own search at four candidates, but this machine should not depend
        // on that to stop: a bound only the other end enforces is not a bound. Twice the expected
        // number leaves ordinary searches untouched and still ends a conversation that has stopped
        // making sense.
        let maximumCandidates = 8
        var measured = 0

        while true {
            measured += 1
            guard measured <= maximumCandidates else {
                return .failed(reason:
                    "The search did not settle after \(maximumCandidates) candidates, so no quality was chosen.")
            }
            latest.set(.measuring)
            progress(.measuring)
            SidecarLog.job.info(
                "Job \(assignment.jobId): measuring quality \(step.quality, privacy: .public)")
            JobLog.say("search", "Measuring quality \(step.quality)")

            // Renewed throughout, like every other stage. It was not, and a search is the longest
            // thing this machine does before it has anything to show: several sample encodes and a
            // VMAF pass each, minutes of them, while the server heard nothing. The lease lapsed,
            // the job went back on the queue, and the next holder started the search again from
            // the beginning — which is what the expired lease on the first search ever run here
            // records.
            let candidate: CandidateMeasurement
            do {
                candidate = try await whileRenewingLease(
                    assignment, pairing: pairing, progress: latest.get
                ) { [step] in
                    await self.measureCandidate(
                        step, assignment, ffmpeg: ffmpeg, source: source, scratch: scratch,
                        preview: preview)
                }
            } catch let problem as SidecarError where problem.endsTheLease {
                throw problem
            } catch {
                return .failed(reason:
                    "The lease could not be renewed while a candidate was being measured.")
            }

            guard case let .measured(windowBytes, logs) = candidate else {
                guard case let .failed(reason) = candidate else { return .failed(reason: "unreachable") }
                SidecarLog.job.error(
                    "Job \(assignment.jobId): \(reason, privacy: .public)")
                JobLog.say("search", "The quality search stopped: \(reason)", level: .warning)
                return .failed(reason: "The quality search stopped: \(reason).")
            }

            let direction: AdaptiveSearchDirection
            do {
                direction = try await whileRenewingLease(assignment, pairing: pairing, progress: latest.get) { [step] in
                    try await persisting {
                        try await client.reportAdaptiveProbe(
                            serverAddress: pairing.serverAddress, credential: pairing.credential,
                            leaseId: assignment.leaseId,
                            quality: step.quality, windowEncodedBytes: windowBytes, logs: logs)
                    }
                }
            } catch let problem as SidecarError where problem.endsTheLease {
                throw problem
            } catch is CancellationError {
                throw CancellationError()
            } catch {
                let problem = (error as? SidecarError).map(Self.describe) ?? "\(error)."
                return .failed(reason: "The measurement could not be reported: \(problem)")
            }

            if let next = direction.nextStep {
                step = next
                continue
            }

            // The search is over. The arguments that come back name the chosen quality; the ones
            // the assignment arrived with were built before any quality existed.
            guard let settled = direction.arguments,
                  let rebuilt = try? AssignmentCommand.validate(
                      settled, outputExtension: assignment.outputExtension)
            else {
                return .failed(reason:
                    "The server chose a quality but sent no usable command to encode with.")
            }

            SidecarLog.job.info("""
                Job \(assignment.jobId): search chose quality \
                \(direction.selectedQuality.map(String.init) ?? "?", privacy: .public)
                """)
            JobLog.say("search", "The server chose quality \(direction.selectedQuality.map(String.init) ?? "?")")
            return .settled(rebuilt)
        }
    }

    /// Encodes one candidate's sample windows and scores each, returning the bytes and raw logs.
    ///
    /// Nil when any part of it could not be done. A partial answer would be worse than none: the
    /// server pools the windows into one score, and a missing window is a different measurement
    /// rather than a smaller one.
    /// What measuring one candidate produced, or why it produced nothing.
    ///
    /// The reason is the point. Every failure below used to be a bare `nil`, which the search
    /// turned into "a sample encode or its measurement could not be completed" — one sentence for
    /// a refused command, an ffmpeg that would not start, one that failed, a sample that encoded
    /// to nothing, and a missing log. None of them named the window, the quality, or a word of
    /// what ffmpeg said, and the scratch directory is deleted on the way out, so afterwards there
    /// is nothing left to look at.
    enum CandidateMeasurement {
        /// One byte count per sample window, in command order, so the server's size forecast can
        /// compare each with the source's own bytes over the same scenes.
        case measured(windowBytes: [Int64], logs: [String])
        case failed(String)
    }

    /// The last few distinct lines of ffmpeg's error output, which is where it says what it
    /// actually objected to. Distinct because a filter error repeats the same line per stream.
    static func tail(_ errorTail: String, lines: Int = 4) -> String {
        var seen: [String] = []
        for line in errorTail.split(whereSeparator: \.isNewline).reversed() {
            let trimmed = line.trimmingCharacters(in: .whitespaces)
            if trimmed.isEmpty || seen.contains(trimmed) { continue }
            seen.append(trimmed)
            if seen.count == lines { break }
        }
        return seen.reversed().joined(separator: " ")
    }

    private func measureCandidate(
        _ step: AdaptiveSearchStep,
        _ assignment: Assignment,
        ffmpeg: URL,
        source: URL,
        scratch: URL,
        preview: @escaping @Sendable (Data) -> Void
    ) async -> CandidateMeasurement {
        // Each refusal named, not counted. Both of these were `compactMap` into a count check, so
        // a command the server sent that this machine would not run became "a sample encode or its
        // measurement could not be completed" — one sentence for five different problems, none of
        // them saying which command, which window, or a word of what ffmpeg said. The Mac spent an
        // afternoon handing every job back with that line while the answer sat in a filter graph
        // nobody could see.
        var commands: [AssignmentCommand] = []
        for (index, argv) in step.sampleCommands.enumerated() {
            do {
                commands.append(
                    try AssignmentCommand.validate(argv, outputExtension: assignment.outputExtension))
            } catch {
                return .failed("""
                    the sample encode for window \(index) at quality \(step.quality) was refused: \(error)
                    """)
            }
        }

        var measurements: [MeasurementCommand] = []
        for (index, argv) in step.measurement.commands.enumerated() {
            do {
                measurements.append(try MeasurementCommand.validate(argv))
            } catch {
                return .failed("""
                    the command to score window \(index) at quality \(step.quality) was refused: \(error)
                    """)
            }
        }

        guard measurements.count == commands.count else {
            return .failed("""
                the server sent \(commands.count) sample encode(s) and \(measurements.count) \
                command(s) to score them with
                """)
        }

        var windowBytes: [Int64] = []
        var logs: [String] = []

        for (index, sample) in commands.enumerated() {
            // Named with the contract's extension, as the encode's own output is: the extension
            // chooses the muxer, so it is part of the command rather than a local convention.
            let encoded = scratch
                .appendingPathComponent("sample-q\(step.quality)-\(index)", isDirectory: false)
                .appendingPathExtension(assignment.outputExtension)
            let log = scratch.appendingPathComponent("sample-vmaf-q\(step.quality)-\(index).json", isDirectory: false)
            // Removed on every exit path: four candidates across three windows is a dozen sample
            // encodes, and keeping only one sample at a time keeps RAM-disk usage inside the
            // job's MemoryWorkPlan allocation alongside the source file.
            defer {
                try? FileManager.default.removeItem(at: encoded)
                try? FileManager.default.removeItem(at: log)
            }

            // A picture from each window as it is sampled. The search is now most of what a job
            // spends its time on — four candidates across three windows — and the film strip sat
            // empty for all of it, because frames were only ever grabbed during the final encode.
            // The window's own start is used rather than the encoder's position: a sample is forty
            // seconds cut from the middle of a title, so its own clock says nothing about where in
            // the film it came from.
            let windowStart = step.measurement.sampling
            let windowPosition = Self.seconds(intoWindow: index, of: windowStart)
            let previewLoop = startPreviewLoop(
                source: source,
                isAudio: assignment.isAudio,
                baseSeconds: windowPosition,
                preview: preview)
            defer { previewLoop?.cancel() }

            let run: (exitCode: Int32, stderr: String)
            do {
                run = try await runner.run(
                    ffmpeg, sample.materialise(input: source, output: encoded),
                    sizeBudget: assignment.maxCandidateBytes.map { OutputSizeBudget(output: encoded, maxBytes: $0) },
                    progress: { _ in })
            } catch let exceeded as OutputSizeExceeded {
                return .failed("sample \(index + 1) at quality \(step.quality) exceeded the \(exceeded.maxBytes)-byte budget")
            } catch {
                return .failed("sample \(index + 1) at quality \(step.quality) could not be started")
            }

            guard run.exitCode == 0 else {
                return .failed("""
                    sample \(index + 1) at quality \(step.quality) would not encode \
                    (ffmpeg exit \(run.exitCode)): \(Self.tail(run.stderr))
                    """)
            }

            guard let size = try? FileManager.default
                .attributesOfItem(atPath: encoded.path)[.size] as? Int64, size > 0
            else {
                return .failed("sample \(index + 1) at quality \(step.quality) encoded to nothing at all")
            }

            windowBytes.append(size)

            // A sample begins at its own first picture, so there is no lead to remove — unlike a
            // finished candidate, where the window is a slice of a whole file.
            guard let prepared = await prepareCandidateFormat(measurements[index].arguments, candidate: encoded),
                  let measurement = try? MeasurementCommand.validate(prepared) else {
                return .failed("the sample's actual format could not be established for VMAF v1")
            }
            guard let scored = try? await runner.run(
                ffmpeg,
                measurement.materialise(
                    distorted: encoded, reference: source, log: log, distortedShift: nil),
                progress: { _ in })
            else {
                return .failed("scoring sample \(index + 1) at quality \(step.quality) could not be started")
            }

            guard scored.exitCode == 0 else {
                return .failed("""
                    sample \(index + 1) at quality \(step.quality) would not score \
                    (ffmpeg exit \(scored.exitCode)): \(Self.tail(scored.stderr))
                    """)
            }

            guard let text = try? String(contentsOf: log, encoding: .utf8), !text.isEmpty else {
                return .failed("""
                    scoring sample \(index + 1) at quality \(step.quality) wrote no libvmaf log
                    """)
            }

            logs.append(text)
        }

        return .measured(windowBytes: windowBytes, logs: logs)
    }

    /// Runs each of the server's measurement commands and reads back its log. Nil means the
    /// measurement could not be made in full — a refused command, a failed ffmpeg, a missing log —
    /// and nothing is reported, so the server never sees half an answer.
    private func measure(
        _ assignment: Assignment, ffmpeg: URL, source: URL, candidate: URL, scratch: URL
    ) async -> [String]? {
        var logs: [String] = []
        let asked = await chooseCommands(assignment, source: source, candidate: candidate)
        var commands: [MeasurementCommand] = []
        for arguments in asked {
            guard let prepared = await prepareCandidateFormat(arguments, candidate: candidate),
                  let command = try? MeasurementCommand.validate(prepared) else { return nil }
            commands.append(command)
        }
        let frameSeconds = commands.contains(where: \.needsDistortedShift)
            ? await TimelineAlignment.frameSeconds(ffprobe: ffprobe, file: source, runner: leadProbe) ?? (1.0 / 25.0)
            : nil

        for (index, command) in commands.enumerated() {
            var distortedShift: String?
            if command.needsDistortedShift {
                guard let frameSeconds,
                      let measured = await TimelineAlignment.measure(
                          ffmpeg: ffmpeg, command: command, source: source, candidate: candidate,
                          frameSeconds: frameSeconds, scratch: scratch, runner: runner)
                else { return nil }
                distortedShift = measured
            }
            SidecarLog.job.info("""
                Job \(assignment.jobId): measuring window \(index + 1)/\(commands.count), \
                distorted shift \(distortedShift ?? "none", privacy: .public)
                """)
            let log = scratch.appendingPathComponent("vmaf-\(index).json", isDirectory: false)
            let materialised = command.materialise(
                distorted: candidate, reference: source, log: log, distortedShift: distortedShift)
            guard let result = try? await runner.run(ffmpeg, materialised, progress: { _ in }), result.exitCode == 0,
                  let contents = try? String(contentsOf: log, encoding: .utf8), !contents.isEmpty
            else {
                SidecarLog.job.error("Job \(assignment.jobId): window \(index) could not be measured")
                return nil
            }
            if let summary = VmafLogSummary.of(contents) {
                SidecarLog.job.info(
                    "Job \(assignment.jobId): window \(index) \(summary, privacy: .public)")
            }
            logs.append(contents)
        }
        return logs
    }

    private func prepareCandidateFormat(_ command: [String], candidate: URL) async -> [String]? {
        guard CandidateVideoFormat.required(command) else { return command }
        guard (try? MeasurementCommand.validate(command)) != nil, let ffprobe else { return nil }
        let result = await leadProbe.run(ffprobe, CandidateVideoFormat.probeArguments(candidate))
        guard result.exitCode == 0 else { return nil }
        return CandidateVideoFormat.resolve(command, probeJSON: result.output)
    }

    /// The frame-by-frame windows when the candidate holds exactly the source's frames, otherwise
    /// the timestamp-paired ones. A count that cannot be read keeps the timestamp pairing every
    /// older server asked for.
    private func chooseCommands(_ assignment: Assignment, source: URL, candidate: URL) async -> [[String]] {
        let quality = assignment.quality
        guard let framePaired = quality.framePairedCommands, !framePaired.isEmpty,
              framePaired.count == quality.commands.count
        else { return quality.commands }
        let sourceFrames = await FramePairing.count(ffprobe: ffprobe, file: source, runner: leadProbe)
        let candidateFrames = await FramePairing.count(ffprobe: ffprobe, file: candidate, runner: leadProbe)
        let paired = FramePairing.applies(source: sourceFrames, candidate: candidateFrames)
        let described = """
            \(candidateFrames.map(String.init) ?? "unknown") candidate frames, \
            \(sourceFrames.map(String.init) ?? "unknown") source frames; pairing \
            \(paired ? "frames by number" : "by timestamp")
            """
        SidecarLog.job.info("Job \(assignment.jobId): \(described, privacy: .public)")
        guard paired, let frames = sourceFrames else { return quality.commands }
        // The server placed these windows at the rate the source reports, before anyone counted it.
        // A variable-frame-rate source holds fewer pictures than that, and a window past its last
        // frame scores nothing, so such a window is measured by timestamp instead.
        let fits = framePaired.map { FramePairing.fitsWithin($0, frames: frames) }
        let outside = fits.filter { !$0 }.count
        if outside > 0 {
            SidecarLog.job.info(
                "Job \(assignment.jobId): \(outside) frame window(s) reach past the source's \(frames) frames; measuring them by timestamp")
        }
        return framePaired.indices.map { fits[$0] ? framePaired[$0] : quality.commands[$0] }
    }

    /// Roughly where in the title a sample window sits, for the preview to seek to.
    ///
    /// The server names the windows only in prose — "Adaptive sample at quality 24" — so this
    /// spreads the grabs across the title rather than pretending to know. It is a picture for a
    /// person to look at, not a measurement, and three stills from three different parts of a film
    /// is exactly what it should show.
    static func seconds(intoWindow index: Int, of sampling: String) -> Double {
        Double(120 + (index * 600))
    }

    /// Keeps the menu's filmstrip alive during stages whose FFmpeg commands do not emit
    /// `-progress` lines (libvmaf scoring during quality search and post-encode verification).
    /// Frames are still only grabbed while the menu is open (`wantsPreviews()`).
    private func startPreviewLoop(
        source: URL,
        isAudio: Bool,
        baseSeconds: Double,
        preview: @escaping @Sendable (Data) -> Void
    ) -> Task<Void, Never>? {
        guard let previewSampler else { return nil }
        let wantsPreviews = self.wantsPreviews
        let sleep = self.sleep
        return Task {
            var step = 0
            while !Task.isCancelled {
                if wantsPreviews() {
                    let position = baseSeconds + Double(step * 15)
                    if let frame = await previewSampler.frame(from: source, atSeconds: position, audio: isAudio) {
                        preview(frame)
                        step += 1
                    }
                }
                do {
                    try await sleep(1.5)
                } catch {
                    break
                }
            }
        }
    }

    /// Says once, per reason, why no picture is appearing.
    ///
    /// Previews were entirely silent: the film strip stayed empty and there was no way to tell a
    /// build with no ffmpeg from a menu nobody had open from a grab that was failing. Once per
    /// reason rather than per frame, because this fires several times a second for the length of
    /// an encode.
    private static let previewSilence = OSAllocatedUnfairLock(initialState: Set<String>())

    static func notePreviewsOff(jobId: Int, because reason: String) {
        let key = "\(jobId):\(reason)"
        let isNew = previewSilence.withLock { seen in seen.insert(key).inserted }
        guard isNew else { return }
        SidecarLog.job.info("Job \(jobId): no frame previews — \(reason, privacy: .public)")
    }

    private func run(
        _ assignment: Assignment,
        pairing: StoredPairing,
        scratch: URL,
        progress: @escaping @Sendable (JobProgress) -> Void,
        preview: @escaping @Sendable (Data) -> Void
    ) async throws -> JobOutcome {
        guard let ffmpeg else {
            return await release(assignment, pairing: pairing, reason: "This build has no ffmpeg to run.")
        }

        let command: AssignmentCommand
        do {
            command = try AssignmentCommand.validate(
                assignment.arguments, outputExtension: assignment.outputExtension)
        } catch let error as AssignmentCommandError {
            return await release(assignment, pairing: pairing, reason: "The server's command was refused: \(error).")
        }

        try FileManager.default.createDirectory(at: scratch, withIntermediateDirectories: true)
        let required = assignment.sourceBytes.addingReportingOverflow(assignment.sourceBytes / 2)
        guard assignment.sourceBytes > 0, !required.overflow else {
            return await release(assignment, pairing: pairing, reason: "The assignment named an invalid source size.")
        }
        let requiredScratch = required.partialValue
        guard let available = availableScratchBytes(scratch) else {
            return await release(
                assignment, pairing: pairing,
                reason: "The Mac could not determine how much scratch space is available, so it did not download the source.")
        }
        guard available >= requiredScratch else {
            return await release(
                assignment, pairing: pairing,
                reason: "The job needs \(requiredScratch) bytes of scratch space, but only \(available) bytes are available.")
        }
        let source = scratch.appendingPathComponent("source", isDirectory: false)
        let candidate = scratch.appendingPathComponent("candidate.\(assignment.outputExtension)", isDirectory: false)
        let latest = LatestProgress(.fetchingSource(received: 0, total: assignment.sourceBytes))

        progress(.fetchingSource(received: 0, total: assignment.sourceBytes))
        JobLog.say("transfer", "Fetching \(assignment.title.isEmpty ? "the original" : assignment.title)")
        let fetchStarted = Date()
        let declaredSourceHash = try await whileRenewingLease(
            assignment, pairing: pairing, progress: latest.get
        ) {
            try await fetchSource(assignment, pairing: pairing, destination: source) { received, total in
                let stage = JobProgress.fetchingSource(received: received, total: total)
                latest.set(stage)
                progress(stage)
            }
        }
        let actualSourceHash = try await hashWhileRenewing(source, assignment, pairing: pairing, progress: latest.get)
        guard actualSourceHash.caseInsensitiveCompare(declaredSourceHash) == .orderedSame else {
            return await release(assignment, pairing: pairing,
                reason: "The source did not arrive intact (hash mismatch), so it was not encoded.")
        }
        JobLog.say("transfer", "Received the original, \(Self.size(Self.bytes(source))) in \(Self.duration(since: fetchStarted))")

        // The per-title quality search, when the server sent one. It runs here, on the encoder that
        // will do the real encode, because a quality proven by measuring one encoder means nothing
        // on another. The server chooses every candidate; this machine measures them.
        var encodeCommand = command
        if let first = assignment.search {
            switch try await runSearch(
                first, assignment, pairing: pairing, ffmpeg: ffmpeg,
                source: source, scratch: scratch, latest: latest, progress: progress,
                preview: preview)
            {
            case .settled(let settled):
                encodeCommand = settled
            case .failed(let reason):
                return await release(assignment, pairing: pairing, reason: reason)
            }
        }

        let arguments = encodeCommand.materialise(input: source, output: candidate)
        JobLog.say("encode", "Encoding with \(assignment.encoder)")
        let encodeStarted = Date()
        latest.set(.encoding(encodedSeconds: 0))
        let encode: (exitCode: Int32, stderr: String)
        do {
            encode = try await whileRenewingLease(
                assignment, pairing: pairing, progress: latest.get
            ) {
                try await runner.run(ffmpeg, arguments,
                    sizeBudget: assignment.maxCandidateBytes.map { OutputSizeBudget(output: candidate, maxBytes: $0) }) {
                    [previewSampler, wantsPreviews] seconds in
                    latest.set(.encoding(encodedSeconds: seconds))
                    progress(.encoding(encodedSeconds: seconds))
                    // Only while someone has the menu open, and never faster than the sampler's own
                    // interval: a frame grab is a whole process, and the encode is the job here.
                    guard let previewSampler else {
                        Self.notePreviewsOff(jobId: assignment.jobId, because: "this build has no ffmpeg to grab one with")
                        return
                    }
                    guard wantsPreviews() else {
                        Self.notePreviewsOff(jobId: assignment.jobId, because: "nothing is watching")
                        return
                    }
                    Task {
                        if let frame = await previewSampler.frame(from: source, atSeconds: seconds, audio: assignment.isAudio) {
                            preview(frame)
                        }
                    }
                }
            }
        } catch let exceeded as OutputSizeExceeded {
            try await reportSize(assignment, pairing: pairing, progress: latest.get) {
                try await client.reportSizeBudgetExceeded(
                    serverAddress: pairing.serverAddress, credential: pairing.credential,
                    leaseId: assignment.leaseId, observedBytes: exceeded.observedBytes)
            }
            return .failed(jobId: assignment.jobId,
                reason: "Size saving: candidate exceeded the \(exceeded.maxBytes)-byte budget; encoding stopped.")
        }

        guard encode.0 == 0 else {
            let detail = encode.1.trimmingCharacters(in: .whitespacesAndNewlines)
            return await release(assignment, pairing: pairing,
                reason: "ffmpeg exited with code \(encode.0)." + (detail.isEmpty ? "" : " \(detail)"),
                failure: "FFmpeg exited with code \(encode.0).\n\(detail)")
        }
        JobLog.say("encode", "Encoded \(Self.size(Self.bytes(candidate))) in \(Self.duration(since: encodeStarted))")

        // The final mux can add bytes between the size monitor's last poll and FFmpeg's exit.
        // Report that as the same terminal lease result before hashing or measuring quality.
        if let maximum = assignment.maxCandidateBytes,
           let size = (try? FileManager.default.attributesOfItem(atPath: candidate.path)[.size] as? NSNumber)?.int64Value,
           size > maximum {
            try await reportSize(assignment, pairing: pairing, progress: latest.get) {
                try await client.reportSizeBudgetExceeded(
                    serverAddress: pairing.serverAddress, credential: pairing.credential,
                    leaseId: assignment.leaseId, observedBytes: size)
            }
            return .failed(jobId: assignment.jobId,
                reason: "Size saving: finished candidate exceeded the \(maximum)-byte budget.")
        }

        if let minimum = assignment.minCandidateBytes,
           let size = (try? FileManager.default.attributesOfItem(atPath: candidate.path)[.size] as? NSNumber)?.int64Value,
           size < minimum {
            try await reportSize(assignment, pairing: pairing, progress: latest.get) {
                try await client.reportSizeBudgetUndershot(
                    serverAddress: pairing.serverAddress, credential: pairing.credential,
                    leaseId: assignment.leaseId, observedBytes: size)
            }
            return .failed(jobId: assignment.jobId,
                reason: "Compression ceiling: finished candidate was below the \(minimum)-byte floor.")
        }

        let candidateHash = try await hashWhileRenewing(candidate, assignment, pairing: pairing, progress: latest.get)

        // The server's measurement, run here and returned as the raw logs. Measuring is the one
        // part of verification this machine may contribute, and it is only an offer: if it
        // cannot be made, the candidate is still delivered and the server measures for itself.
        if assignment.quality.measure, !assignment.quality.commands.isEmpty {
            JobLog.say("measure", "Measuring quality on this Mac")
            progress(.measuring)
            latest.set(.measuring)
            let previewLoop = startPreviewLoop(
                source: source, isAudio: assignment.isAudio, baseSeconds: 120, preview: preview)
            defer { previewLoop?.cancel() }
            let logs = try await whileRenewingLease(
                assignment, pairing: pairing, progress: latest.get
            ) {
                await measure(assignment, ffmpeg: ffmpeg, source: source, candidate: candidate, scratch: scratch)
            }
            if let logs {
                do {
                    // Waited for like any other report: a server that leaves measuring to its workers
                    // fails a file that arrives without its scores.
                    try await whileRenewingLease(assignment, pairing: pairing, progress: latest.get) {
                        try await persisting {
                            try await client.reportQuality(
                                serverAddress: pairing.serverAddress, credential: pairing.credential,
                                leaseId: assignment.leaseId, sourceSha256: declaredSourceHash,
                                candidateSha256: candidateHash, logs: logs)
                        }
                    }
                } catch let SidecarError.deliveryRefused(reason) {
                    JobLog.say("measure", "The server did not accept the quality scores: \(reason)", level: .warning)
                } catch let problem as SidecarError where !problem.endsTheLease && assignment.fullVerification == nil {
                    // This server measures any file that arrives without scores, so the encode is still worth sending.
                    JobLog.say("measure", "The quality scores could not be sent: \(Self.describe(problem))", level: .warning)
                }
            }
        }

        if let verification = assignment.fullVerification {
            JobLog.say("measure", "Checking the result on this Mac")
            progress(.measuring)
            latest.set(.measuring)
            let previewLoop = startPreviewLoop(
                source: source, isAudio: assignment.isAudio, baseSeconds: 120, preview: preview)
            defer { previewLoop?.cancel() }
            let evidence = try await whileRenewingLease(assignment, pairing: pairing, progress: latest.get) {
                try await FullVerification(runner: runner).measure(contract: verification, ffmpeg: ffmpeg,
                    ffprobe: ffprobe, source: source, candidate: candidate, scratch: scratch,
                    sourceHash: declaredSourceHash, candidateHash: candidateHash)
            }
            try await whileRenewingLease(assignment, pairing: pairing, progress: latest.get) {
                try await persisting {
                    try await client.reportVerification(serverAddress: pairing.serverAddress, credential: pairing.credential,
                        leaseId: assignment.leaseId, evidence: evidence)
                }
            }
        }

        let candidateBytes = (try? FileManager.default
            .attributesOfItem(atPath: candidate.path)[.size] as? NSNumber)?.int64Value ?? 0
        progress(.delivering(sent: 0, total: candidateBytes))
        JobLog.say("transfer", "Sending the result, \(Self.size(candidateBytes))")
        let sendStarted = Date()
        latest.set(.delivering(sent: 0, total: candidateBytes))
        let receipt = try await whileRenewingLease(
            assignment, pairing: pairing, progress: latest.get
        ) {
            try await deliver(
                assignment, pairing: pairing, candidate: candidate,
                sourceSha256: declaredSourceHash, candidateSha256: candidateHash
            ) { sent, total in
                let stage = JobProgress.delivering(sent: sent, total: total)
                latest.set(stage)
                progress(stage)
            }
        }
        JobLog.say("transfer", "The server has the result, after \(Self.duration(since: sendStarted))")
        return .delivered(jobId: receipt.jobId, bytes: receipt.bytes)
    }

    static func bytes(_ file: URL) -> Int64 {
        (try? FileManager.default.attributesOfItem(atPath: file.path)[.size] as? NSNumber)?.int64Value ?? 0
    }

    static func size(_ bytes: Int64) -> String { ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file) }

    static func duration(since start: Date) -> String { duration(Date().timeIntervalSince(start)) }

    static func duration(_ interval: TimeInterval) -> String {
        let seconds = Int(interval.rounded())
        if seconds < 60 { return "\(seconds) s" }
        if seconds < 3600 { return "\(seconds / 60) min \(seconds % 60) s" }
        return "\(seconds / 3600) h \(seconds % 3600 / 60) min"
    }

    /// Hands the job back, waiting for a server that is away for as long as it could still be holding
    /// the job for this Mac. After that the lease has lapsed and the server has reclaimed the job, so
    /// it is over here too. Only a hand-back cut short, by sleeping, quitting or unpairing, stays unconfirmed.
    private func release(
        _ assignment: Assignment, pairing: StoredPairing, reason: String, failure: String? = nil,
        capacityUnavailable: Bool = false
    ) async -> JobOutcome {
        // Stopping says nothing about the file, and an encoder that was stopped looks just like one that
        // failed. Told of a failure, the server would hold it against the file and keep it from this Mac.
        let interrupted = Task.isCancelled
        let reason = interrupted ? "The job was cancelled on this machine." : reason
        var failures = 0
        while true {
            do {
                if interrupted {
                    try await client.releaseForInterruption(
                        serverAddress: pairing.serverAddress, credential: pairing.credential, leaseId: assignment.leaseId)
                    return .released(jobId: assignment.jobId, reason: reason)
                }
                try await client.release(
                    serverAddress: pairing.serverAddress, credential: pairing.credential,
                    leaseId: assignment.leaseId, capacityUnavailable: capacityUnavailable, failure: failure)
                return capacityUnavailable
                    ? .capacityBlocked(jobId: assignment.jobId, reason: reason)
                    : .released(jobId: assignment.jobId, reason: reason)
            } catch let problem as SidecarError where problem.endsTheLease {
                return .leaseLost(jobId: assignment.jobId, reason: reason)
            } catch {
                guard Date() < lapses(assignment) else {
                    return .leaseLost(jobId: assignment.jobId,
                        reason: "\(reason) The server was away for longer than it holds a job, so the job could not be handed back.")
                }
                guard !Task.isCancelled else {
                    return .unconfirmed(jobId: assignment.jobId, reason: "\(reason) The hand-back was not acknowledged.")
                }
                failures += 1
                // Stopping ends the wait, not the hand-back: it gets one more try.
                try? await sleep(min(30, Double(failures) * 2))
            }
        }
    }

    private func reportSize(
        _ assignment: Assignment, pairing: StoredPairing, progress: @escaping @Sendable () -> JobProgress,
        report: @escaping @Sendable () async throws -> Void
    ) async throws {
        try await whileRenewingLease(assignment, pairing: pairing, progress: progress) { try await persisting(report) }
    }

    /// Reads a whole film, which can take longer than the server holds a job for, so the lease is renewed meanwhile.
    private func hashWhileRenewing(
        _ file: URL, _ assignment: Assignment, pairing: StoredPairing, progress: @escaping @Sendable () -> JobProgress
    ) async throws -> String {
        try await whileRenewingLease(assignment, pairing: pairing, progress: progress) { [hash] in try hash(file) }
    }

    /// Streams the file through SHA-256 so a multi-gigabyte source is never held in memory.
    static func sha256(of file: URL) throws -> String {
        let handle = try FileHandle(forReadingFrom: file)
        defer { try? handle.close() }
        var hasher = SHA256()
        // FileHandle leaves each chunk to an autorelease pool, which would otherwise keep them all until the film was read.
        while try autoreleasepool(invoking: {
            guard let chunk = try handle.read(upToCount: 1 << 20), !chunk.isEmpty else { return false }
            try Task.checkCancellation()
            hasher.update(data: chunk)
            return true
        }) {}
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }

    private static func describe(_ error: SidecarError) -> String {
        switch error {
        case let .unreachable(description): return "The server could not be reached: \(description)"
        case let .unexpectedResponse(status): return "The server replied unexpectedly (HTTP \(status))."
        case let .remoteWorkersDisabled(reason): return reason
        case let .transferFailed(reason): return reason
        case let .deliveryRefused(reason): return reason
        case let .storageFull(reason): return reason
        case let .uploadMoved(reason): return reason
        case let .fileBusy(reason): return reason
        default: return "\(error)"
        }
    }
}
