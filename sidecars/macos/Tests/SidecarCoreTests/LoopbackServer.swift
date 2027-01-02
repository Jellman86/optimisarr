import Foundation
import Network

/// A small HTTP server on this Mac, so a test can send its requests through the real `URLSession`.
///
/// A stand-in transport answers a cancelled task as readily as a running one, which is how a hand-back
/// that never left the Mac once passed its tests.
final class LoopbackServer: @unchecked Sendable {
    struct Reply: Sendable {
        var status: Int
        var type = "application/json; charset=utf-8"
        var headers: [String: String] = [:]
        var body = Data()

        static let noContent = Reply(status: 204)
        static func json(_ status: Int, _ text: String) -> Reply { Reply(status: status, body: Data(text.utf8)) }
        /// What a reverse proxy shows while the container behind it restarts.
        static func proxyPage(_ status: Int) -> Reply {
            Reply(status: status, type: "text/html", body: Data("<html><body><h1>\(status)</h1></body></html>".utf8))
        }
        /// A refusal in the server's own words. Its program-readable values are under `args`.
        static func conflict(_ code: String, args: String = "null") -> Reply {
            json(409, #"{"code":"\#(code)","error":"The server's own reason.","args":\#(args),"details":null}"#)
        }
        static let leaseRemoved = json(404, #"{"code":"worker.lease.notFound","error":"No lease with that id."}"#)
    }

    private let listener: NWListener
    private let queue = DispatchQueue(label: "optimisarr.loopback-server")
    private let gate = NSLock()
    private let answer: @Sendable (String, Int) -> Reply?
    private var seen: [String] = []
    private var open: [NWConnection] = []

    /// Every request so far, as `METHOD /path`.
    var requests: [String] { gate.withLock { seen } }
    func count(_ suffix: String) -> Int { requests.filter { $0.hasSuffix(suffix) }.count }
    var address: String { "http://127.0.0.1:\(listener.port!.rawValue)" }

    /// - Parameter answer: given `METHOD /path` and how many times it has been asked before. Nil accepts the
    ///   request and never answers it.
    init(_ answer: @escaping @Sendable (String, Int) -> Reply?) async throws {
        self.answer = answer
        let parameters = NWParameters.tcp
        parameters.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: .any)
        listener = try NWListener(using: parameters)
        listener.newConnectionHandler = { [weak self] connection in
            guard let self else { return }
            gate.withLock { open.append(connection) }
            connection.start(queue: queue)
            receive(connection, Data())
        }
        let ready = AsyncStream<Void>.makeStream()
        listener.stateUpdateHandler = { state in
            switch state {
            case .ready, .failed: ready.continuation.finish()
            default: break
            }
        }
        listener.start(queue: queue)
        for await _ in ready.stream {}
        guard listener.port != nil else { throw URLError(.cannotConnectToHost) }
    }

    func stop() {
        listener.cancel()
        for connection in gate.withLock({ open }) { connection.cancel() }
    }

    private func receive(_ connection: NWConnection, _ received: Data) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 1 << 20) { [weak self] data, _, ended, error in
            guard let self, error == nil else { return }
            let request = received + (data ?? Data())
            guard let head = request.range(of: Data("\r\n\r\n".utf8)) else {
                if !ended { receive(connection, request) }
                return
            }
            let lines = String(decoding: request[..<head.lowerBound], as: UTF8.self).components(separatedBy: "\r\n")
            let length = lines.first { $0.lowercased().hasPrefix("content-length:") }
                .flatMap { Int($0.split(separator: ":")[1].trimmingCharacters(in: .whitespaces)) } ?? 0
            guard request.count - head.upperBound >= length else { return receive(connection, request) }
            let asked = lines[0].split(separator: " ").prefix(2).joined(separator: " ")
            let before = gate.withLock { () -> Int in
                defer { seen.append(asked) }
                return seen.filter { $0 == asked }.count
            }
            guard let reply = answer(asked, before) else { return }
            var text = "HTTP/1.1 \(reply.status) Reply\r\nConnection: close\r\nContent-Type: \(reply.type)\r\nContent-Length: \(reply.body.count)\r\n"
            for (name, value) in reply.headers { text += "\(name): \(value)\r\n" }
            connection.send(content: Data((text + "\r\n").utf8) + reply.body, completion: .contentProcessed { _ in connection.cancel() })
        }
    }
}
