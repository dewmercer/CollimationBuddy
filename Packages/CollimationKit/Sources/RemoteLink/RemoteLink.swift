import Foundation
import Network

/// Host/remote messaging over Network.framework + Bonjour.
public enum RemoteLink {
    public static let bonjourServiceType = "_collimbuddy._tcp"
    public static let protocolVersion = 1

    /// TCP with Nagle off (small control messages should go out at once), plus peer-to-peer
    /// WiFi so a remote can reach a phone that is joined to the telescope's SkyPortal network.
    static func parameters() -> NWParameters {
        let tcp = NWProtocolTCP.Options()
        tcp.noDelay = true
        let params = NWParameters(tls: nil, tcp: tcp)
        params.includePeerToPeer = true
        return params
    }
}

/// One framed TCP connection. All callbacks run on `queue`.
final class WireConnection: @unchecked Sendable {
    let connection: NWConnection
    private let queue: DispatchQueue
    private var reader = WireReader()
    private var cancelled = false

    var onReady: (() -> Void)?
    var onMessage: ((WireMessage) -> Void)?
    var onClose: ((String?) -> Void)?

    init(_ connection: NWConnection, queue: DispatchQueue) {
        self.connection = connection
        self.queue = queue
    }

    func start() {
        connection.stateUpdateHandler = { [weak self] state in
            guard let self else { return }
            switch state {
            case .ready: self.onReady?()
            case .failed(let error): self.close(error.localizedDescription)
            case .waiting(let error): self.close(error.localizedDescription)
            case .cancelled: self.close(nil)
            default: break
            }
        }
        connection.start(queue: queue)
        receive()
    }

    private func receive() {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 256 * 1024) { [weak self] data, _, isComplete, error in
            guard let self, !self.cancelled else { return }
            if let data, !data.isEmpty {
                do {
                    for m in try self.reader.append(data) { self.onMessage?(m) }
                } catch {
                    self.close("Received malformed data")
                    return
                }
            }
            if isComplete || error != nil {
                self.close(error?.localizedDescription)
                return
            }
            self.receive()
        }
    }

    func send(_ data: Data, completion: (@Sendable () -> Void)? = nil) {
        guard !cancelled else { return }
        connection.send(content: data, completion: .contentProcessed { _ in completion?() })
    }

    func close(_ reason: String?) {
        guard !cancelled else { return }
        cancelled = true
        connection.cancel()
        onClose?(reason)
        onReady = nil
        onMessage = nil
        onClose = nil
    }
}
