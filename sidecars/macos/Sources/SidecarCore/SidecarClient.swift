import Foundation

/// Why a pairing or check-in attempt failed, in terms the menu bar can explain to a person.
///
/// The server distinguishes these cases deliberately, so the client keeps them distinct rather
/// than collapsing everything into "failed". Telling someone their code expired is actionable;
/// telling them "error 401" is not.
public enum SidecarError: Error, Equatable, Sendable {
    /// The URL is not something that can be reached.
    case invalidServerAddress

    /// The PIN was wrong, spent, expired, or entered incorrectly too many times.
    case pairingRejected(reason: String)

    /// This build and the server share no protocol version. Neither side can fix that at runtime.
    case protocolIncompatible(reason: String)

    /// The credential is unknown or was revoked by the operator. Requires pairing again.
    case credentialRejected

    /// Remote workers are switched off on the server.
    case remoteWorkersDisabled(reason: String)

    /// The server answered, but not in a way this build understands.
    case unexpectedResponse(status: Int)

    /// A claim was unreadable and its hand-back could not be confirmed.
    case unconfirmedClaim

    /// The server could not be reached at all.
    case unreachable(description: String)

    /// The lease this job runs under is no longer this worker's: it lapsed, was released, or the
    /// job moved on without it. Whatever was being done for it is finished with.
    case leaseLost(reason: String)

    /// A source or candidate transfer did not complete.
    case transferFailed(reason: String)

    /// The server holds a different number of bytes than this side believed; resume from there.
    case uploadOffsetMismatch(serverHolds: Int64)

    /// The server declined the delivered candidate; the reason is its own sentence.
    case deliveryRefused(reason: String)

    /// The server's staging storage lacks free space (HTTP 507) to accept more bytes right now.
    case storageFull(reason: String)
}

public extension SidecarError {
    /// Whether the server has said this worker's lease or credential is finished with.
    ///
    /// Everything else — unreachable, a 502 from a proxy while the container restarts, a status
    /// this build does not recognise — is the server having a moment, and says nothing about
    /// whether the lease is still this worker's.
    var endsTheLease: Bool {
        switch self {
        case .leaseLost, .credentialRejected: return true
        default: return false
        }
    }

    /// Whether the same request may be answered a little later: the server was away, or a proxy in
    /// front of it answered in its place.
    var mayPass: Bool {
        switch self {
        case .unreachable, .transferFailed: return true
        case let .unexpectedResponse(status): return status >= 500 || [404, 408, 429].contains(status)
        default: return false
        }
    }

    /// Whether the server has looked at what this worker delivered and said no. A judgement, not a
    /// failure to reach anyone, so offering the same bytes again would only get the same answer.
    var isRefusal: Bool {
        if case .deliveryRefused = self { return true }
        return false
    }
}

/// The server's acknowledgement of a delivered candidate: accepted for verification, not yet judged.
public struct DeliveryReceipt: Sendable, Equatable {
    public let jobId: Int
    public let bytes: Int64
    public let candidateSha256: String
}

/// The result of a successful pairing. The credential is returned exactly once and is not
/// recoverable from the server afterwards, so it must be persisted immediately.
public struct PairingResult: Sendable, Equatable {
    public let workerId: Int
    public let credential: String
    public let protocolVersion: Int
}

/// Supported colour schemes mirrored from the main Optimisarr server.
public enum SidecarColourScheme: String, Sendable, Equatable, CaseIterable {
    case pulse
    case green
    case blue

    public init?(wireValue: String?) {
        guard let raw = wireValue?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased(),
              let matched = Self(rawValue: raw)
        else { return nil }
        self = matched
    }

    public static func normalise(_ value: String?) -> SidecarColourScheme {
        SidecarColourScheme(wireValue: value) ?? .pulse
    }
}

/// The server's acknowledgement of a check-in.
public struct HeartbeatResult: Sendable, Equatable {
    public let workerId: Int
    public let protocolVersion: Int
    public let heartbeatInterval: TimeInterval
    /// The operator asked this machine to finish what it holds and take no more. Absent from an
    /// older server's response, which reads as not draining.
    public let draining: Bool
    /// The server's release when this sidecar is older than it. Nil when current, or when the
    /// server is older than the one that started saying so.
    public let update: SidecarUpdate?
    /// The server's active colour scheme ("pulse", "green", or "blue"), or nil when omitted/unknown.
    public let colourScheme: SidecarColourScheme?

    public init(
        workerId: Int,
        protocolVersion: Int,
        heartbeatInterval: TimeInterval,
        draining: Bool,
        update: SidecarUpdate?,
        colourScheme: SidecarColourScheme? = nil
    ) {
        self.workerId = workerId
        self.protocolVersion = protocolVersion
        self.heartbeatInterval = heartbeatInterval
        self.draining = draining
        self.update = update
        self.colourScheme = colourScheme
    }
}

/// A newer release the server says this sidecar should install.
///
/// This Mac never updates itself. An older sidecar can fail good work while looking healthy, so it
/// says so in its menu and offers the release page; installing stays the person's decision.
public struct SidecarUpdate: Sendable, Equatable {
    public let version: String
    public let releasePage: URL

    /// Only the project's own release pages over HTTPS. The menu opens this in a browser, and a
    /// server — or anything answering as one — must not be able to send that browser elsewhere.
    public init?(version: String?, url: String?) {
        guard let version, !version.isEmpty, version.count <= 32,
              let url, let parsed = URL(string: url),
              parsed.scheme == "https", parsed.host == "github.com",
              parsed.path.hasPrefix("/Jellman86/optimisarr/releases/"),
              !parsed.path.contains("..")
        else { return nil }
        self.version = version
        self.releasePage = parsed
    }
}

/// Performs HTTP so the client can be tested without a network. Bodies that may be gigabytes —
/// a source coming down, a candidate going up — stream to and from files rather than through
/// memory, hence the two file-shaped calls beside the ordinary one.
public protocol HTTPTransport: Sendable {
    func send(_ request: URLRequest) async throws -> (Data, HTTPURLResponse)
    func download(_ request: URLRequest, to destination: URL) async throws -> HTTPURLResponse
    func upload(_ request: URLRequest, fromFile file: URL) async throws -> (Data, HTTPURLResponse)
}

public struct URLSessionTransport: HTTPTransport {
    private let session: URLSession

    public init(session: URLSession = URLSession(configuration: .ephemeral)) {
        self.session = session
    }

    public func send(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        let (data, response) = try await session.data(for: request)
        guard let http = response as? HTTPURLResponse else {
            throw SidecarError.unexpectedResponse(status: 0)
        }
        return (data, http)
    }

    public func download(_ request: URLRequest, to destination: URL) async throws -> HTTPURLResponse {
        try Task.checkCancellation()
        let (bytes, response) = try await session.bytes(for: request)
        guard let http = response as? HTTPURLResponse else {
            throw SidecarError.unexpectedResponse(status: 0)
        }
        guard http.statusCode == 200 || http.statusCode == 206 else { return http }
        if !FileManager.default.fileExists(atPath: destination.path) {
            guard FileManager.default.createFile(atPath: destination.path, contents: nil) else {
                throw SidecarError.transferFailed(reason: "The source working file could not be created.")
            }
        }
        let output = try FileHandle(forWritingTo: destination)
        defer { try? output.close() }
        let originalLength = try output.seekToEnd()
        let rollbackLength: UInt64 = http.statusCode == 200 ? 0 : originalLength
        if http.statusCode == 200 { try output.truncate(atOffset: 0); try output.seek(toOffset: 0) }
        do {
            var buffer = Data()
            buffer.reserveCapacity(256 * 1024)
            for try await byte in bytes {
                buffer.append(byte)
                if buffer.count == 256 * 1024 {
                    try Task.checkCancellation()
                    try output.write(contentsOf: buffer)
                    buffer.removeAll(keepingCapacity: true)
                }
            }
            try Task.checkCancellation()
            if !buffer.isEmpty { try output.write(contentsOf: buffer) }
        } catch {
            // A retry starts at the last complete range, never after a partial HTTP body.
            try output.truncate(atOffset: rollbackLength)
            throw error
        }
        return http
    }

    public func upload(_ request: URLRequest, fromFile file: URL) async throws -> (Data, HTTPURLResponse) {
        let (data, response) = try await session.upload(for: request, fromFile: file)
        guard let http = response as? HTTPURLResponse else {
            throw SidecarError.unexpectedResponse(status: 0)
        }
        return (data, http)
    }
}

/// Speaks the Optimisarr worker protocol.
///
/// Written against the published contract rather than by reading the server's source, which is the
/// point of having a second implementation: a client that only works because it shares assumptions
/// with the server tests nothing about the contract.
public struct SidecarClient: Sendable {
    private let transport: HTTPTransport
    /// This Mac's part of its jobs' logs.
    public let log: JobLogSpool
    /// This Mac's own operational logs shipped to the main container.
    public let deviceLog: DeviceLogSpool
    private let downloadChunkBytes: Int64

    public init(
        transport: HTTPTransport = URLSessionTransport(),
        downloadChunkBytes: Int64 = 64 * 1024 * 1024,
        log: JobLogSpool = .shared,
        deviceLog: DeviceLogSpool = .shared
    ) {
        self.log = log
        self.deviceLog = deviceLog
        self.transport = transport
        self.downloadChunkBytes = max(1, downloadChunkBytes)
    }

    /// Redeems a PIN and returns the credential. The PIN is single-use: a failure here generally
    /// means the operator must issue a new one rather than retry this call.
    public func pair(
        serverAddress: String,
        pin: String,
        capabilities: SidecarCapabilities
    ) async throws -> PairingResult {
        let url = try Self.endpoint(serverAddress, "/api/workers/pair")

        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        var body: [String: Any] = [
            // Sent as typed by the operator. The server tolerates the grouping spaces people read
            // aloud, so there is no need to strip them here and risk mangling a valid code.
            "code": pin,
            "name": capabilities.name,
            "operatingSystem": capabilities.operatingSystem,
            "architecture": capabilities.architecture,
            "protocolMinimum": WorkerProtocol.minimum,
            "protocolMaximum": WorkerProtocol.maximum,
            "videoEncoders": capabilities.videoEncoders,
            "audioEncoders": capabilities.audioEncoders,
            "hardwareDecoders": capabilities.hardwareDecoders,
            "vmaf": capabilities.vmaf.rawValue,
            "freeScratchBytes": capabilities.freeScratchBytes,
            "maxConcurrency": capabilities.maxConcurrency,
            "sidecarVersion": SidecarBuild.version,
        ]
        if let proof = capabilities.perceptual { body["perceptual"] = proof.wire }
        request.httpBody = try JSONSerialization.data(withJSONObject: body)

        let (data, response) = try await perform(request)

        switch response.statusCode {
        case 200:
            guard
                let body = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                let workerId = body["workerId"] as? Int,
                let credential = body["credential"] as? String,
                let version = body["protocolVersion"] as? Int
            else {
                throw SidecarError.unexpectedResponse(status: 200)
            }
            // What is waiting belongs to whichever server this Mac was paired with before.
            log.clear()
            deviceLog.clear()
            return PairingResult(workerId: workerId, credential: credential, protocolVersion: version)
        case 401:
            throw SidecarError.pairingRejected(reason: Self.message(data) ?? "That pairing code was not accepted.")
        case 403:
            throw SidecarError.remoteWorkersDisabled(reason: Self.message(data) ?? "Remote workers are turned off.")
        case 409:
            throw SidecarError.protocolIncompatible(reason: Self.message(data) ?? "Incompatible protocol version.")
        case let status:
            throw SidecarError.unexpectedResponse(status: status)
        }
    }

    /// Reports in. The returned interval comes from the server so this app paces itself from the
    /// control plane rather than hard-coding a value that could drift out of step with the
    /// server's offline threshold.
    /// Checks in, and says again what this machine can do.
    ///
    /// Capabilities ride along rather than being sent only at pairing. This app re-probes itself
    /// on every launch, so a rebuilt FFmpeg or an encoder that stopped opening used to be known
    /// here and nowhere else: the server went on scheduling against whatever was true when the
    /// two were first introduced, and only pairing again corrected it.
    public func heartbeat(
        serverAddress: String,
        credential: String,
        freeScratchBytes: Int64,
        maxConcurrency: Int,
        capabilities: SidecarCapabilities? = nil,
        load: MachineLoad? = nil
    ) async throws -> HeartbeatResult {
        let url = try Self.endpoint(serverAddress, "/api/workers/heartbeat")

        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue("Bearer \(credential)", forHTTPHeaderField: "Authorization")
        // Sent on every check-in, not only at pairing: upgrading this app does not re-pair it, so
        // a version recorded once would be wrong from the first upgrade onwards. Unconditional,
        // unlike the capabilities below, because it costs nothing and it is the field an operator
        // reads to answer "is this machine running the build I installed?".
        var body: [String: Any] = [
            "freeScratchBytes": freeScratchBytes,
            "maxConcurrency": maxConcurrency,
            "sidecarVersion": SidecarBuild.version,
            "protocolMinimum": WorkerProtocol.minimum,
            "protocolMaximum": WorkerProtocol.maximum,
        ]
        if let capabilities {
            body["videoEncoders"] = capabilities.videoEncoders
            body["audioEncoders"] = capabilities.audioEncoders
            body["hardwareDecoders"] = capabilities.hardwareDecoders
            body["vmaf"] = capabilities.vmaf.rawValue
            if let proof = capabilities.perceptual { body["perceptual"] = proof.wire }
        }
        // Only what was actually measured. A machine whose CPU ticks could not be read, or whose
        // first reading has nothing to compare against, sends nothing rather than a zero the
        // Workers tab would draw as an idle Mac.
        if let cpu = load?.cpu { body["cpuBusyFraction"] = cpu }
        if let gpu = load?.gpu { body["gpuBusyFraction"] = gpu }
        request.httpBody = try JSONSerialization.data(withJSONObject: body)

        let (data, response) = try await perform(request)

        switch response.statusCode {
        case 200:
            guard
                let body = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                let workerId = body["workerId"] as? Int,
                let version = body["protocolVersion"] as? Int,
                let seconds = body["heartbeatIntervalSeconds"] as? Int
            else {
                throw SidecarError.unexpectedResponse(status: 200)
            }
            log.serverWants(body["logLevel"] as? String)
            deviceLog.serverWants(body["logLevel"] as? String)
            await sendLog(serverAddress: serverAddress, credential: credential, limit: 3)
            await sendDeviceLog(serverAddress: serverAddress, credential: credential, limit: 3)
            return HeartbeatResult(
                workerId: workerId,
                protocolVersion: version,
                // Guarded rather than trusted outright: a zero or negative interval from a
                // malformed response would otherwise become a tight polling loop against the
                // server.
                heartbeatInterval: TimeInterval(max(5, seconds)),
                draining: body["draining"] as? Bool ?? false,
                update: SidecarUpdate(
                    version: body["updateVersion"] as? String, url: body["updateUrl"] as? String),
                colourScheme: SidecarColourScheme(wireValue: body["colourScheme"] as? String)
            )
        case 401:
            // Unknown or revoked. Either way this credential is finished and the app must stop
            // presenting it and ask to be paired again.
            throw SidecarError.credentialRejected
        case 403:
            throw SidecarError.remoteWorkersDisabled(reason: Self.message(data) ?? "Remote workers are turned off.")
        case let status:
            throw SidecarError.unexpectedResponse(status: status)
        }
    }

    /// Asks for work. `nil` is the ordinary answer most of the time: nothing this worker can run
    /// is queued, and that is not an error.
    public func claim(serverAddress: String, credential: String) async throws -> Assignment? {
        var request = try authorised(serverAddress, "/api/workers/claim", credential: credential, method: "POST")
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = Data("{}".utf8)

        let (data, response) = try await perform(request)
        switch response.statusCode {
        case 200:
            guard let assignment = Assignment.decode(data) else {
                try await releaseUnreadableClaim(data, serverAddress: serverAddress, credential: credential)
                throw SidecarError.unexpectedResponse(status: 200)
            }
            return assignment
        case 204:
            return nil
        case 401:
            throw SidecarError.credentialRejected
        case 403:
            throw SidecarError.remoteWorkersDisabled(reason: Self.message(data) ?? "Remote workers are turned off.")
        case let status:
            throw SidecarError.unexpectedResponse(status: status)
        }
    }

    private func releaseUnreadableClaim(_ data: Data, serverAddress: String, credential: String) async throws {
        guard let leaseId = NativeWireJSON.uniqueLeaseId(data) else { throw SidecarError.unconfirmedClaim }
        do {
            try await release(serverAddress: serverAddress, credential: credential, leaseId: leaseId.uuidString)
        } catch let error as SidecarError where error.endsTheLease {
            // Expiry, revocation or an already-ended lease is also authoritative.
        } catch { throw SidecarError.unconfirmedClaim }
    }

    /// Extends the claim. Throws `leaseLost` when the server no longer recognises it as ours,
    /// which is the signal to stop the work being done under it. The renewal also says where the
    /// job has got to, which is the only progress the server ever hears about a remote encode:
    /// the stage by name, and ffmpeg's own encoded seconds, which the server scales against the
    /// source duration because this side never learns it.
    public func renew(
        serverAddress: String, credential: String, leaseId: String,
        progress: JobProgress? = nil,
        load: MachineLoad? = nil
    ) async throws {
        var request = try authorised(
            serverAddress, "/api/workers/leases/\(leaseId)/renew", credential: credential, method: "POST")
        var body: [String: Any] = [:]
        if let progress {
            body["stage"] = Self.stageName(progress)
            if case let .encoding(seconds) = progress {
                body["encodedSeconds"] = seconds
            }
        }
        // Load rides the renewal as well as the check-in, because this is where it matters: a
        // renewal happens every few seconds while a job runs, so the figure an operator watches
        // during an encode is current rather than up to a check-in interval old.
        if let cpu = load?.cpu { body["cpuBusyFraction"] = cpu }
        if let gpu = load?.gpu { body["gpuBusyFraction"] = gpu }
        if !body.isEmpty {
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            request.httpBody = try JSONSerialization.data(withJSONObject: body)
        }
        let (data, response) = try await perform(request)
        try Self.checkLease(response.statusCode, data)
        if let body = try? JSONSerialization.jsonObject(with: data) as? [String: Any], let level = body["logLevel"] as? String {
            log.serverWants(level)
        }
    }

    /// The server's `RemoteStage` names. Sent as names because the two sides are versioned apart.
    static func stageName(_ progress: JobProgress) -> String {
        switch progress {
        case let .stageOnly(stage): return stage.rawValue
        case .fetchingSource: return "FetchingSource"
        case .encoding: return "Encoding"
        case .measuring: return "Measuring"
        case .delivering: return "Delivering"
        }
    }

    /// Returns the raw libvmaf logs for the commands the assignment carried, bound to both hashes,
    /// before the candidate is delivered. The server parses and pools them; nothing is computed
    /// here. A refusal is reported as `deliveryRefused` so the caller can carry on and deliver:
    /// the server will simply measure for itself.
    /// Reports what this machine measured for one candidate, and returns what to do next.
    ///
    /// The verdict is not sent, only the evidence: whether a candidate met the target needs the
    /// library's policy and the pooling rules, and both live on the server. This machine encodes,
    /// scores, and says what it saw.
    public func reportAdaptiveProbe(
        serverAddress: String, credential: String, leaseId: String,
        quality: Int, windowEncodedBytes: [Int64], logs: [String]
    ) async throws -> AdaptiveSearchDirection {
        var request = try authorised(
            serverAddress, "/api/workers/leases/\(leaseId)/quality-probe",
            credential: credential, method: "POST")
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: [
            "quality": quality,
            // The total is what every server reads; the split is what lets a newer one say which
            // scenes grew. A server that predates the split ignores it.
            "encodedBytes": windowEncodedBytes.reduce(0, +),
            "windowEncodedBytes": windowEncodedBytes,
            "logs": logs,
        ])

        let (data, response) = try await perform(request)
        switch response.statusCode {
        case 200:
            guard
                let body = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                let direction = AdaptiveSearchDirection(json: body)
            else { throw SidecarError.unexpectedResponse(status: 200) }
            return direction
        case 409 where Self.code(data) == "worker.search.notRequested":
            // The search is over but the lease is not, as after an answer that was lost on its way here.
            // The job has to be handed back, or the server keeps it for this Mac until the lease lapses.
            throw SidecarError.unexpectedResponse(status: 409)
        case 409:
            // The lease has gone, so the search has gone with it: the evidence is bound to this
            // machine's encoder and the next holder starts again.
            throw SidecarError.leaseLost(reason: Self.message(data) ?? "That lease is no longer held.")
        case let status:
            throw SidecarError.unexpectedResponse(status: status)
        }
    }

    public func reportVerification(
        serverAddress: String, credential: String, leaseId: String, evidence: FullVerificationEvidence
    ) async throws {
        var request = try authorised(serverAddress, "/api/workers/leases/\(leaseId)/verification",
            credential: credential, method: "POST")
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONEncoder().encode(evidence)
        let (data, response) = try await perform(request)
        switch response.statusCode {
        case 200:
            return
        case 400, 409, 413:
            throw SidecarError.deliveryRefused(reason: Self.message(data) ?? "Full verification evidence was refused.")
        case let status:
            try Self.checkLease(status, data)
        }
    }

    public func reportQuality(
        serverAddress: String, credential: String, leaseId: String,
        sourceSha256: String, candidateSha256: String, logs: [String]
    ) async throws {
        var request = try authorised(
            serverAddress, "/api/workers/leases/\(leaseId)/quality", credential: credential, method: "POST")
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: [
            "sourceSha256": sourceSha256,
            "candidateSha256": candidateSha256,
            "logs": logs,
        ])
        let (data, response) = try await perform(request)
        switch response.statusCode {
        case 200:
            return
        case 400, 409, 413:
            throw SidecarError.deliveryRefused(reason: Self.message(data) ?? "The server declined the quality evidence.")
        case 403:
            // A proxy can block this large a request by itself. If the lease really is gone, the next renewal says so.
            throw SidecarError.unexpectedResponse(status: 403)
        case let status:
            try Self.checkLease(status, data)
        }
    }

    /// Hands the job back so the server can reassign it. Tolerant of a lease already gone.
    /// A failure, such as FFmpeg's error, is sent with it; an older server reads no body.
    public func release(
        serverAddress: String, credential: String, leaseId: String, capacityUnavailable: Bool = false,
        failure: String? = nil
    ) async throws {
        let action = capacityUnavailable ? "capacity-unavailable" : "release"
        try await release(serverAddress: serverAddress, credential: credential, leaseId: leaseId, action: action,
                          failure: capacityUnavailable ? nil : failure)
    }

    /// The longest failure report sent. FFmpeg's own explanation is at the end, so the end is kept.
    static let maximumFailureLength = 8000

    static func boundedFailure(_ failure: String) -> String {
        let text = failure.trimmingCharacters(in: .whitespacesAndNewlines)
        return text.count <= maximumFailureLength ? text : String(text.suffix(maximumFailureLength))
    }

    /// Runtime interruption says nothing about this worker's ability to encode the file.
    public func releaseForInterruption(serverAddress: String, credential: String, leaseId: String) async throws {
        try await release(serverAddress: serverAddress, credential: credential, leaseId: leaseId, action: "interrupted")
    }

    private func release(
        serverAddress: String, credential: String, leaseId: String, action: String, failure: String? = nil
    ) async throws {
        var request = try authorised(
            serverAddress, "/api/workers/leases/\(leaseId)/\(action)", credential: credential, method: "POST")
        if let failure {
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            request.httpBody = try JSONSerialization.data(withJSONObject: ["failure": Self.boundedFailure(failure)])
        }
        let (data, response) = try await perform(request)
        try Self.checkLease(response.statusCode, data)
    }

    public func reportSizeBudgetExceeded(
        serverAddress: String, credential: String, leaseId: String, observedBytes: Int64
    ) async throws {
        var request = try authorised(serverAddress,
            "/api/workers/leases/\(leaseId)/size-budget-exceeded", credential: credential, method: "POST")
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: ["observedBytes": observedBytes])
        let (data, response) = try await perform(request)
        try Self.checkLease(response.statusCode, data)
    }

    public func reportSizeBudgetUndershot(
        serverAddress: String, credential: String, leaseId: String, observedBytes: Int64
    ) async throws {
        var request = try authorised(serverAddress,
            "/api/workers/leases/\(leaseId)/size-budget-undershot", credential: credential, method: "POST")
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONSerialization.data(withJSONObject: ["observedBytes": observedBytes])
        let (data, response) = try await perform(request)
        try Self.checkLease(response.statusCode, data)
    }

    /// Fetches the source for a lease to a file and returns the hash the server declared for it,
    /// so the caller can prove the transfer arrived intact before encoding a byte of it.
    public func fetchSource(
        serverAddress: String, credential: String, leaseId: String, to destination: URL,
        progress: @escaping @Sendable (_ received: Int64, _ total: Int64) -> Void = { _, _ in }
    ) async throws -> String {
        var offset = Self.fileSize(destination)
        var declaredHash: String?

        while true {
            var request = try authorised(
                serverAddress, "/api/workers/leases/\(leaseId)/source", credential: credential, method: "GET")
            let width = downloadChunkBytes - 1
            let end = offset > Int64.max - width ? Int64.max : offset + width
            request.setValue("bytes=\(offset)-\(end)", forHTTPHeaderField: "Range")

            let response: HTTPURLResponse
            do {
                response = try await transport.download(request, to: destination)
            } catch let error as SidecarError {
                throw error
            } catch {
                throw SidecarError.transferFailed(reason: "The source transfer failed: \(error.localizedDescription)")
            }
            switch response.statusCode {
            case 200:
                // The whole file in one body: nothing to count on the way, so report it complete.
                let size = Self.fileSize(destination)
                progress(size, size)
                return try Self.sourceHash(response, status: 200)
            case 206:
                let hash = try Self.sourceHash(response, status: 206)
                if let declaredHash, declaredHash.caseInsensitiveCompare(hash) != .orderedSame {
                    try? Self.truncate(destination, to: offset)
                    throw SidecarError.transferFailed(reason: "The source changed while it was being downloaded.")
                }
                declaredHash = hash

                guard let range = Self.contentRange(response), range.start == offset else {
                    try? Self.truncate(destination, to: offset)
                    throw SidecarError.transferFailed(reason: "The server returned an invalid source byte range.")
                }
                let expectedSize = range.end + 1
                guard Self.fileSize(destination) == expectedSize else {
                    try? Self.truncate(destination, to: offset)
                    throw SidecarError.transferFailed(reason: "The source range did not arrive in full.")
                }
                progress(expectedSize, range.total)
                if expectedSize == range.total {
                    return hash
                }
                offset = expectedSize
            case 401:
                throw SidecarError.credentialRejected
            // The body of a refused download is not read, but the server's own answers are always JSON
            // and a proxy's page, shown while the container behind it restarts, is not.
            case 404 where response.mimeType != "application/json":
                throw SidecarError.unexpectedResponse(status: 404)
            case 403, 404, 409:
                throw SidecarError.leaseLost(reason: "The source is no longer available for this lease.")
            case let status:
                throw SidecarError.unexpectedResponse(status: status)
            }
        }
    }

    private static func sourceHash(_ response: HTTPURLResponse, status: Int) throws -> String {
        guard let hash = response.value(forHTTPHeaderField: "X-Optimisarr-Source-Sha256"), !hash.isEmpty else {
            throw SidecarError.unexpectedResponse(status: status)
        }
        return hash
    }

    private static func contentRange(_ response: HTTPURLResponse) -> (start: Int64, end: Int64, total: Int64)? {
        guard
            let value = response.value(forHTTPHeaderField: "Content-Range"),
            value.hasPrefix("bytes ")
        else { return nil }
        let parts = value.dropFirst("bytes ".count).split(separator: "/", maxSplits: 1)
        guard parts.count == 2, let total = Int64(parts[1]) else { return nil }
        let bounds = parts[0].split(separator: "-", maxSplits: 1)
        guard
            bounds.count == 2,
            let start = Int64(bounds[0]),
            let end = Int64(bounds[1]),
            start >= 0,
            end >= start,
            total > end
        else { return nil }
        return (start, end, total)
    }

    private static func fileSize(_ file: URL) -> Int64 {
        (try? FileManager.default.attributesOfItem(atPath: file.path)[.size] as? NSNumber)?.int64Value ?? 0
    }

    private static func truncate(_ file: URL, to size: Int64) throws {
        let handle = try FileHandle(forWritingTo: file)
        defer { try? handle.close() }
        try handle.truncate(atOffset: UInt64(size))
    }

    /// Delivers the candidate, declaring both hashes so the server can bind the file to the
    /// exact source it was encoded from and refuse anything it cannot.
    public func deliver(
        serverAddress: String, credential: String, leaseId: String,
        file: URL, sourceSha256: String, candidateSha256: String
    ) async throws -> DeliveryReceipt {
        var request = try authorised(
            serverAddress, "/api/workers/leases/\(leaseId)/result", credential: credential, method: "POST")
        request.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type")
        request.setValue(sourceSha256, forHTTPHeaderField: "X-Optimisarr-Source-Sha256")
        request.setValue(candidateSha256, forHTTPHeaderField: "X-Optimisarr-Candidate-Sha256")

        let data: Data
        let response: HTTPURLResponse
        do {
            (data, response) = try await transport.upload(request, fromFile: file)
        } catch let error as SidecarError {
            throw error
        } catch {
            throw SidecarError.transferFailed(reason: "The candidate upload failed: \(error.localizedDescription)")
        }

        return try Self.receipt(data, response)
    }

    /// Artwork is decoration for the active job card; anything larger is not worth holding in memory.
    public static let maximumArtworkBytes = 1024 * 1024

    /// The leased title's poster or cover art, or nil when the server has none, predates the route,
    /// or returns something that is not a small image. Never throws: missing artwork cannot affect a job.
    public func fetchArtwork(serverAddress: String, credential: String, leaseId: String) async -> Data? {
        guard var request = try? authorised(
            serverAddress, "/api/workers/leases/\(leaseId)/artwork", credential: credential, method: "GET")
        else { return nil }
        request.timeoutInterval = 10
        guard let (data, response) = try? await transport.send(request),
              response.statusCode == 200,
              let contentType = response.value(forHTTPHeaderField: "Content-Type")?
                  .split(separator: ";").first?
                  .trimmingCharacters(in: .whitespacesAndNewlines)
                  .lowercased(),
              contentType.hasPrefix("image/"),
              !data.isEmpty, data.count <= Self.maximumArtworkBytes
        else { return nil }
        return data
    }

    /// How much of a resumable upload the server already holds for this lease. Nil when the
    /// server predates resumable delivery, which is the signal to upload in one piece instead.
    public func uploadOffset(serverAddress: String, credential: String, leaseId: String) async throws -> Int64? {
        let request = try authorised(
            serverAddress, "/api/workers/leases/\(leaseId)/result/offset", credential: credential, method: "GET")
        let (data, response) = try await perform(request)
        switch response.statusCode {
        case 200:
            guard
                let body = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                let bytes = (body["bytes"] as? NSNumber)?.int64Value
            else { throw SidecarError.unexpectedResponse(status: 200) }
            return bytes
        case 404, 405:
            return nil
        case 401:
            throw SidecarError.credentialRejected
        case 403, 409:
            throw SidecarError.leaseLost(reason: Self.message(data) ?? "That lease is no longer this worker's.")
        case 413:
            throw SidecarError.deliveryRefused(reason: Self.message(data) ?? "The candidate exceeds the server's upload byte budget.")
        case 507:
            throw SidecarError.storageFull(reason: Self.message(data) ?? "The server's staging storage lacks free space for this candidate.")
        case let status:
            throw SidecarError.unexpectedResponse(status: status)
        }
    }

    /// Appends one chunk at the offset the server holds. Returns the server's new offset, or
    /// throws `uploadOffsetMismatch` naming the real offset when the two sides disagree.
    public func uploadChunk(
        serverAddress: String, credential: String, leaseId: String, offset: Int64, chunk: Data
    ) async throws -> Int64 {
        var request = try authorised(
            serverAddress, "/api/workers/leases/\(leaseId)/result", credential: credential, method: "PATCH")
        request.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type")
        request.setValue(String(offset), forHTTPHeaderField: "X-Optimisarr-Offset")
        request.httpBody = chunk
        let (data, response) = try await perform(request)
        switch response.statusCode {
        case 200:
            guard
                let body = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                let bytes = (body["bytes"] as? NSNumber)?.int64Value
            else { throw SidecarError.unexpectedResponse(status: 200) }
            return bytes
        case 409:
            if let body = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
               let details = body["details"] as? [String: Any],
               let bytes = (details["bytes"] as? NSNumber)?.int64Value {
                throw SidecarError.uploadOffsetMismatch(serverHolds: bytes)
            }
            throw SidecarError.leaseLost(reason: Self.message(data) ?? "That lease is no longer this worker's.")
        case 413:
            throw SidecarError.deliveryRefused(reason: Self.message(data) ?? "The candidate exceeds the server's upload byte budget.")
        case 507:
            throw SidecarError.storageFull(reason: Self.message(data) ?? "The server's staging storage lacks free space for this candidate.")
        case let status:
            throw Self.refusal(status, data)
        }
    }

    /// Finishes a chunked delivery with both hashes; the server hashes what it assembled and
    /// judges it exactly as a single-shot upload.
    public func completeUpload(
        serverAddress: String, credential: String, leaseId: String,
        sourceSha256: String, candidateSha256: String
    ) async throws -> DeliveryReceipt {
        var request = try authorised(
            serverAddress, "/api/workers/leases/\(leaseId)/result/complete", credential: credential, method: "POST")
        request.setValue(sourceSha256, forHTTPHeaderField: "X-Optimisarr-Source-Sha256")
        request.setValue(candidateSha256, forHTTPHeaderField: "X-Optimisarr-Candidate-Sha256")
        let (data, response) = try await perform(request)
        return try Self.receipt(data, response)
    }

    private static func receipt(_ data: Data, _ response: HTTPURLResponse) throws -> DeliveryReceipt {
        switch response.statusCode {
        case 202:
            guard
                let body = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                let jobId = (body["jobId"] as? NSNumber)?.intValue,
                let bytes = (body["bytes"] as? NSNumber)?.int64Value,
                let hash = body["candidateSha256"] as? String
            else {
                throw SidecarError.unexpectedResponse(status: 202)
            }
            return DeliveryReceipt(jobId: jobId, bytes: bytes, candidateSha256: hash)
        case 400, 409, 413:
            throw SidecarError.deliveryRefused(reason: message(data) ?? "The server declined the candidate.")
        case 507:
            throw SidecarError.storageFull(reason: message(data) ?? "The server's staging storage lacks free space for this candidate.")
        case let status:
            throw refusal(status, data)
        }
    }

    private static func checkLease(_ status: Int, _ data: Data) throws {
        guard status != 200, status != 204 else { return }
        throw refusal(status, data)
    }

    /// What an unsuccessful answer about a lease means.
    private static func refusal(_ status: Int, _ data: Data) -> SidecarError {
        switch status {
        case 401:
            return .credentialRejected
        // A proxy answers 404 while the container behind it restarts. Only the server's own code says the job is gone.
        case 404 where code(data) != "worker.lease.notFound":
            return .unexpectedResponse(status: 404)
        case 403, 404, 409:
            return .leaseLost(reason: message(data) ?? "That lease is no longer this worker's.")
        default:
            return .unexpectedResponse(status: status)
        }
    }

    /// Sends this Mac's waiting log lines, oldest job first, for at most `limit` seconds.
    ///
    /// Never throws: a log that cannot be sent waits for a later check-in, and costs the job nothing.
    /// - Parameter leaseId: only that job's lines, when given.
    public func sendLog(serverAddress: String, credential: String, limit: TimeInterval, leaseId: String? = nil) async {
        guard log.wanted, log.beginSending() else { return }
        defer { log.endSending() }
        let deadline = Date().addingTimeInterval(limit)
        while Date() < deadline, let batch = log.next(leaseId: leaseId) {
            do {
                var request = try authorised(serverAddress, "/api/workers/leases/\(batch.leaseId)/log", credential: credential, method: "POST")
                request.timeoutInterval = max(1, deadline.timeIntervalSinceNow)
                request.setValue("application/json", forHTTPHeaderField: "Content-Type")
                // The lines are already JSON, exactly as they will be stored.
                request.httpBody = Data("{\"sentAt\":\"\(JobLogSpool.timestamp(Date()))\",\"lines\":[\(batch.lines.joined(separator: ","))]}".utf8)
                let (data, response) = try await perform(request)
                switch response.statusCode {
                case 200..<300, 400, 413:
                    // Lines the server cannot read will be no better next time, and must not hold up the rest.
                    log.sent(batch)
                case 404, 410:
                    log.discard(leaseId: batch.leaseId)
                case 403 where (try? JSONSerialization.jsonObject(with: data) as? [String: Any])?["code"] as? String == "worker.lease.notHolder":
                    log.discard(leaseId: batch.leaseId)
                default:
                    return
                }
            } catch {
                return
            }
        }
    }

    /// Sends this Mac's operational log lines to the main container, for at most `limit` seconds.
    ///
    /// Never throws: an older server or transient error costs nothing to jobs or check-ins.
    public func sendDeviceLog(serverAddress: String, credential: String, limit: TimeInterval) async {
        guard deviceLog.wanted, deviceLog.beginSending() else { return }
        defer { deviceLog.endSending() }
        let deadline = Date().addingTimeInterval(limit)
        while Date() < deadline, let batch = deviceLog.next() {
            do {
                var request = try authorised(serverAddress, "/api/workers/log", credential: credential, method: "POST")
                request.timeoutInterval = max(1, deadline.timeIntervalSinceNow)
                request.setValue("application/json", forHTTPHeaderField: "Content-Type")
                request.httpBody = Data("{\"sentAt\":\"\(JobLogSpool.timestamp(Date()))\",\"sessionId\":\"\(batch.sessionId)\",\"lines\":[\(batch.lines.joined(separator: ","))]}".utf8)
                let (_, response) = try await perform(request)
                switch response.statusCode {
                case 200..<300, 400, 413:
                    deviceLog.sent(batch)
                case 404, 405:
                    deviceLog.markUnsupported()
                    return
                default:
                    return
                }
            } catch {
                return
            }
        }
    }

    private func authorised(
        _ serverAddress: String, _ path: String, credential: String, method: String
    ) throws -> URLRequest {
        var request = URLRequest(url: try Self.endpoint(serverAddress, path))
        request.httpMethod = method
        request.setValue("Bearer \(credential)", forHTTPHeaderField: "Authorization")
        return request
    }

    private func perform(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        do {
            return try await transport.send(request)
        } catch let error as SidecarError {
            throw error
        } catch {
            throw SidecarError.unreachable(description: error.localizedDescription)
        }
    }

    /// Builds an endpoint from whatever the operator typed. People paste `192.168.1.10:8787`
    /// without a scheme far more often than not, so assume `http://` rather than failing — this is
    /// a LAN tool, and refusing a schemeless address would be pedantry that helps nobody.
    static func endpoint(_ serverAddress: String, _ path: String) throws -> URL {
        var trimmed = serverAddress.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { throw SidecarError.invalidServerAddress }

        if !trimmed.lowercased().hasPrefix("http://") && !trimmed.lowercased().hasPrefix("https://") {
            trimmed = "http://" + trimmed
        }
        while trimmed.hasSuffix("/") {
            trimmed.removeLast()
        }

        guard let url = URL(string: trimmed + path), url.host != nil else {
            throw SidecarError.invalidServerAddress
        }
        return url
    }

    /// The server's machine-readable errors carry a human sentence in `error`. Surfacing that
    /// rather than inventing wording keeps the explanation the operator sees consistent with the
    /// one Optimisarr itself would give.
    static func message(_ data: Data) -> String? {
        guard
            let body = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
            let message = body["error"] as? String,
            !message.isEmpty
        else {
            return nil
        }
        return message
    }

    /// The part of the server's error meant for programs, such as `worker.lease.notFound`.
    private static func code(_ data: Data) -> String? {
        (try? JSONSerialization.jsonObject(with: data) as? [String: Any])?["code"] as? String
    }
}
