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
        /// A new remote wants to pair: show its PIN until `pairingEnded`.
        case pairingRequested(PairingRequest)
        /// The PIN was entered, or the remote gave up.
        case pairingEnded(id: String)
        case failed(String)
    }

    public let events: AsyncStream<Event>
    private let continuation: AsyncStream<Event>.Continuation

    private let queue = DispatchQueue(label: "RemoteHost", qos: .userInitiated)
    private let deviceName: String
    private let advertise: Bool
    private let pairing: PairingStore

    // queue only
    private var listener: NWListener?
    private var peers: [ObjectIdentifier: Peer] = [:]
    private var lastState: Data?
    private var frameID: UInt64 = 0

    /// Only touched on `queue`.
    private final class Peer: @unchecked Sendable {
        let wire: WireConnection
        let id = UUID().uuidString
        let nonce = Pairing.randomBytes(32)
        var remoteID: String?
        var greeted = false       // paired and admitted; receives state and frames
        var pin: String?          // shown on screen while this remote pairs
        var pinAttemptsLeft = Pairing.maxPINAttempts
        var sendingFrame = false  // one frame in flight at a time; newer frames replace waiting ones
        init(_ wire: WireConnection) { self.wire = wire }
    }

    /// - Parameters:
    ///   - advertise: publish a Bonjour service (off in tests that connect by port).
    ///   - pairing: the remotes this scope camera has paired with.
    public init(deviceName: String, advertise: Bool = true, pairing: PairingStore = .pairedRemotes) {
        self.deviceName = deviceName
        self.advertise = advertise
        self.pairing = pairing
        (events, continuation) = AsyncStream.makeStream(of: Event.self)
    }

    /// Unpairs every remote and disconnects those connected now; each must enter a new PIN
    /// next time it connects.
    public func forgetPairedRemotes() {
        queue.async { [self] in
            pairing.removeAll()
            for p in peers.values where p.greeted { p.wire.close("Unpaired") }
        }
    }

    public func start() {
        queue.async { [self] in
            guard listener == nil else { return }
            do {
                let l = try NWListener(using: RemoteLink.parameters(), on: .any)
                if advertise {
                    l.service = NWListener.Service(name: deviceName, type: RemoteLink.bonjourServiceType)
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
            for p in peers.values {
                if p.pin != nil { continuation.yield(.pairingEnded(id: p.id)) }
                p.wire.close(nil)
            }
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
        wire.onReady = { [weak self, weak peer] in
            guard let self, let peer else { return }
            let hello = HelloInfo(deviceName: self.deviceName, deviceID: self.pairing.localID, nonce: peer.nonce)
            if let data = try? WireCodec.encodeJSON(HostMessage.hello(hello)) { peer.wire.send(data) }
        }
        wire.onMessage = { [weak self, weak peer] message in
            guard let self, let peer, case .json(let data) = message,
                  let command = try? JSONDecoder().decode(RemoteCommand.self, from: data) else { return }
            switch command {
            case .hello(let info):
                self.greet(peer, info)
            case .pairingPIN(let proof):
                self.checkPIN(peer, proof)
            default:
                if peer.greeted { self.continuation.yield(.command(command)) }
            }
        }
        wire.onClose = { [weak self, weak peer] _ in
            guard let self else { return }
            if let peer, peer.pin != nil { self.continuation.yield(.pairingEnded(id: peer.id)) }
            self.peers[key] = nil
            self.continuation.yield(.viewersChanged(self.viewerCount))
        }
        peers[key] = peer
        wire.start()
    }

    private var viewerCount: Int { peers.values.filter(\.greeted).count }

    /// Admits a paired remote straight away; anything else must pair with a PIN first.
    private func greet(_ peer: Peer, _ info: HelloInfo) {
        guard info.protocolVersion == RemoteLink.protocolVersion else {
            peer.wire.close("Incompatible version")
            return
        }
        guard peer.remoteID == nil, let remoteID = info.deviceID, !remoteID.isEmpty else {
            peer.wire.close("Invalid hello")
            return
        }
        peer.remoteID = remoteID
        if let proof = info.proof, let token = pairing.token(for: remoteID),
           Pairing.verify(proof, secret: token, nonce: peer.nonce) {
            admit(peer, newToken: nil)
            return
        }
        let pin = Pairing.newPIN()
        peer.pin = pin
        continuation.yield(.pairingRequested(PairingRequest(id: peer.id, deviceName: info.deviceName, pin: pin)))
        send(.pinRequired(attemptsLeft: peer.pinAttemptsLeft), to: peer)
    }

    private func checkPIN(_ peer: Peer, _ proof: Data) {
        guard !peer.greeted, let pin = peer.pin, let remoteID = peer.remoteID else { return }
        if Pairing.verify(proof, secret: Data(pin.utf8), nonce: peer.nonce) {
            peer.pin = nil
            continuation.yield(.pairingEnded(id: peer.id))
            let token = Pairing.randomBytes(32)
            pairing.setToken(token, for: remoteID)
            admit(peer, newToken: token)
        } else {
            peer.pinAttemptsLeft -= 1
            guard let data = try? WireCodec.encodeJSON(HostMessage.pinRequired(attemptsLeft: peer.pinAttemptsLeft)) else { return }
            if peer.pinAttemptsLeft > 0 {
                peer.wire.send(data)
            } else {
                // Tell the remote why before hanging up.
                peer.wire.send(data) { [weak peer] in peer?.wire.close("Wrong PIN") }
            }
        }
    }

    private func admit(_ peer: Peer, newToken: Data?) {
        peer.greeted = true
        send(.welcome(token: newToken), to: peer)
        if let s = lastState { peer.wire.send(s) }
        continuation.yield(.viewersChanged(viewerCount))
    }

    private func send(_ message: HostMessage, to peer: Peer) {
        if let data = try? WireCodec.encodeJSON(message) { peer.wire.send(data) }
    }
}
