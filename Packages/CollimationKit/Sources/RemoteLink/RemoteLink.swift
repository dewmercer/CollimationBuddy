import Foundation
import Network

/// Host/remote messaging over Network.framework + Bonjour.
public enum RemoteLink {
    public static let bonjourServiceType = "_collimbuddy._tcp"

    /// Shown when the system blocks this app from the local network (Wi‑Fi connections).
    public static var localNetworkDeniedMessage: String {
        #if os(macOS)
        "macOS is blocking local network access for Collimation Buddy. Turn it on in System Settings › Privacy & Security › Local Network, then quit and reopen the app."
        #else
        "Local network access is off for Collimation Buddy. Turn it on in Settings › Privacy & Security › Local Network, then try again."
        #endif
    }
    public static let protocolVersion = 8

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

/// A reliable, ordered message pipe to one peer: TCP (`WireConnection`) or Bluetooth LE
/// (`BLEServerLink`, `BLEClientLink`). Everything, callbacks included, runs on the owner's queue.
/// How a remote reached the scope camera.
public enum LinkKind: String, Sendable, Equatable {
    case network
    /// Bluetooth LE, L2CAP channel (the fast path).
    case l2cap
    /// Bluetooth LE, GATT characteristics (the fallback).
    case gatt

    public var title: String {
        switch self {
        case .network: "WiFi"
        case .l2cap: "Bluetooth · L2CAP"
        case .gatt: "Bluetooth · GATT"
        }
    }
}

protocol WireTransport: AnyObject, Sendable {
    /// Known once ready (Bluetooth decides between L2CAP and GATT while connecting).
    var linkKind: LinkKind { get }
    var onReady: (() -> Void)? { get set }
    var onMessage: ((WireMessage) -> Void)? { get set }
    var onClose: ((String?) -> Void)? { get set }
    /// Bluetooth: send smaller frames and fewer state updates.
    var isLowBandwidth: Bool { get }
    func start()
    /// `completion` runs once the data has been handed to the link (on the owner's queue).
    func send(_ data: Data, completion: (@Sendable () -> Void)?)
    /// Closes the link; `onClose` is called with `reason`.
    func close(_ reason: String?)
}

extension WireTransport {
    func send(_ data: Data) { send(data, completion: nil) }
}

/// One framed TCP connection. All callbacks run on `queue`.
final class WireConnection: WireTransport, @unchecked Sendable {
    let isLowBandwidth = false
    let linkKind = LinkKind.network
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
            case .failed(let error): self.close(self.reason(for: error))
            case .waiting(let error): self.close(self.reason(for: error))
            case .cancelled: self.close(nil)
            default: break
            }
        }
        connection.start(queue: queue)
        receive()
    }

    /// The device's privacy setting, not the network, is the usual reason a Mac or iPad cannot
    /// reach the scope camera; the system error alone ("No route to host") does not say so.
    private func reason(for error: NWError) -> String {
        if connection.currentPath?.unsatisfiedReason == .localNetworkDenied {
            return RemoteLink.localNetworkDeniedMessage
        }
        return error.localizedDescription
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

    func send(_ data: Data, completion: (@Sendable () -> Void)?) {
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
