import CollimationCore
import Foundation
import Network

/// Runs on the scope-camera phone: advertises over Bonjour, accepts remotes, sends them the
/// session state and the live image, and passes their commands on.
public final class RemoteHost: @unchecked Sendable {
    public enum Event: Sendable {
        /// Listening; the port is useful for tests and diagnostics.
        case ready(port: UInt16)
        case viewersChanged(Int)
        case command(RemoteCommand)
        case failed(String)
    }

    public let events: AsyncStream<Event>
    private let continuation: AsyncStream<Event>.Continuation

    private let queue = DispatchQueue(label: "RemoteHost", qos: .userInitiated)
    private let hello: HelloInfo
    private let advertise: Bool

    // queue only
    private var listener: NWListener?
    private var peers: [ObjectIdentifier: Peer] = [:]
    private var lastState: Data?
    private var frameID: UInt64 = 0

    /// Only touched on `queue`.
    private final class Peer: @unchecked Sendable {
        let wire: WireConnection
        var greeted = false       // received a compatible hello
        var sendingFrame = false  // one frame in flight at a time; newer frames replace waiting ones
        init(_ wire: WireConnection) { self.wire = wire }
    }

    /// - Parameter advertise: publish a Bonjour service (off in tests that connect by port).
    public init(deviceName: String, advertise: Bool = true) {
        hello = HelloInfo(deviceName: deviceName)
        self.advertise = advertise
        (events, continuation) = AsyncStream.makeStream(of: Event.self)
    }

    public func start() {
        queue.async { [self] in
            guard listener == nil else { return }
            do {
                let l = try NWListener(using: RemoteLink.parameters(), on: .any)
                if advertise {
                    l.service = NWListener.Service(name: hello.deviceName, type: RemoteLink.bonjourServiceType)
                }
                l.stateUpdateHandler = { [weak self, weak l] state in
                    guard let self else { return }
                    switch state {
                    case .ready: self.continuation.yield(.ready(port: l?.port?.rawValue ?? 0))
                    case .failed(let e): self.continuation.yield(.failed(e.localizedDescription))
                    default: break
                    }
                }
                l.newConnectionHandler = { [weak self] conn in self?.accept(conn) }
                l.start(queue: queue)
                listener = l
            } catch {
                continuation.yield(.failed(error.localizedDescription))
            }
        }
    }

    public func stop() {
        queue.async { [self] in
            listener?.cancel()
            listener = nil
            for p in peers.values { p.wire.close(nil) }
            peers.removeAll()
            continuation.yield(.viewersChanged(0))
        }
    }

    /// Sends the session state to every remote (and to remotes that connect later).
    public func publish(state: SessionState) {
        guard let data = try? WireCodec.encodeJSON(HostMessage.state(state)) else { return }
        queue.async { [self] in
            lastState = data
            for p in peers.values where p.greeted { p.wire.send(data) }
        }
    }

    /// Sends a frame to every remote that is not still receiving the previous one.
    /// The JPEG is only encoded when at least one remote can take it.
    public func publish(frame image: LumaImage, result: AnalysisResult?) {
        queue.async { [self] in
            let ready = peers.values.filter { $0.greeted && !$0.sendingFrame }
            guard !ready.isEmpty, let jpeg = ImageCodec.encodeJPEG(image) else { return }
            frameID += 1
            let header = FrameHeader(frameID: frameID, width: image.width, height: image.height, result: result)
            guard let headerData = try? JSONEncoder().encode(header) else { return }
            let data = WireCodec.encode(.frame(header: headerData, image: jpeg))
            for p in ready {
                p.sendingFrame = true
                p.wire.send(data) { [weak p] in p?.sendingFrame = false } // runs on `queue`
            }
        }
    }

    // MARK: queue

    private func accept(_ connection: NWConnection) {
        let wire = WireConnection(connection, queue: queue)
        let peer = Peer(wire)
        let key = ObjectIdentifier(peer)
        wire.onReady = { [weak self, weak wire] in
            guard let self, let wire, let hello = try? WireCodec.encodeJSON(HostMessage.hello(self.hello)) else { return }
            wire.send(hello)
        }
        wire.onMessage = { [weak self, weak peer] message in
            guard let self, let peer, case .json(let data) = message,
                  let command = try? JSONDecoder().decode(RemoteCommand.self, from: data) else { return }
            if case .hello(let info) = command {
                guard info.protocolVersion == RemoteLink.protocolVersion else {
                    peer.wire.close("Incompatible version")
                    return
                }
                peer.greeted = true
                if let s = self.lastState { peer.wire.send(s) }
                self.continuation.yield(.viewersChanged(self.peers.values.filter(\.greeted).count))
            } else if peer.greeted {
                self.continuation.yield(.command(command))
            }
        }
        wire.onClose = { [weak self] _ in
            guard let self else { return }
            self.peers[key] = nil
            self.continuation.yield(.viewersChanged(self.peers.values.filter(\.greeted).count))
        }
        peers[key] = peer
        wire.start()
    }
}
