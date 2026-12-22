// Packages/CollimationKit/Sources/RemoteLink/RemoteHost.swift
//
// Purpose:
//   The scope camera's side of the link: accepting remotes, pairing them, and sending them the
//   session's state and frames.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import CryptoKit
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
        /// Why Bluetooth remotes cannot connect (Bluetooth off or not allowed), or nil.
        case bluetoothProblem(String?)
        case failed(String)
    }

    public let events: AsyncStream<Event>
    private let continuation: AsyncStream<Event>.Continuation

    private let queue = DispatchQueue(label: "RemoteHost", qos: .userInitiated)
    private let deviceName: String
    private let advertise: Bool
    private let pairing: PairingStore
    /// Monotonic time, seconds.
    private let uptime: @Sendable () -> TimeInterval

    // queue only
    private var started = false
    private var listener: NWListener?
    private var lastPeer = 0
    private var bluetoothEnabled = false
    private var advertiser: BLEAdvertiser?
    private var peers: [ObjectIdentifier: Peer] = [:]
    private var lastState: Data?
    private var frameID: UInt64 = 0
    private var lockout = PairingLockout()

    /// What remotes that have not been admitted yet may use up, and other delays.
    struct Limits: Sendable {
        /// Seconds a new connection has to introduce itself.
        var helloTime: TimeInterval = 10
        /// Seconds the user has to enter a PIN.
        var pairingTime: TimeInterval = 180
        /// Connections that have not been admitted; when one more arrives, the oldest is dropped.
        var maxUnadmitted = 8
        /// PINs shown at a time; when one more remote wants to pair, the oldest is dropped.
        var maxPairing = 3
        /// Seconds before listening is tried again after it failed.
        var listenerRetry: TimeInterval = 5
    }

    /// Tests: set before `start` and `attach`.
    var limits = Limits()
    /// Tests: makes the network listener.
    var makeListener: () throws -> NWListener = { try NWListener(using: RemoteLink.parameters(), on: .any) }

    /// Only touched on `queue`.
    private final class Peer: @unchecked Sendable {
        let wire: WireTransport
        let number: Int           // counts up, so a smaller one is older
        let id = UUID().uuidString
        let nonce = Pairing.randomBytes(32)
        var remoteID: String?
        var greeted = false       // paired and admitted; receives state and frames
        var pin: String?          // shown on screen while this remote pairs
        var pinAttemptsLeft = Pairing.maxPINAttempts
        var sendingFrame = false  // one frame in flight at a time; newer frames replace waiting ones
        // Bluetooth: state is sent at most every `lowBandwidthStateInterval`, newest wins.
        var sendingState = false
        var pendingState: Data?
        // Encryption (see `LinkSecurity`): this connection's key, then the keys once admitted.
        let keyAgreement = Curve25519.KeyAgreement.PrivateKey()
        var transcript: Data?
        var remoteKey: Data?
        var sealer: LinkSealer?
        var opener: LinkOpener?
        /// A remote that has just connected.
        /// - Parameters:
        ///   - wire: The link to it.
        ///   - number: Counts the connections, so that the oldest can be found.
        init(_ wire: WireTransport, number: Int) {
            self.wire = wire
            self.number = number
        }

        /// Sends an encoded message, sealed once the remote is admitted.
        /// - Parameters:
        ///   - data: The encoded message.
        ///   - completion: Called once the link has taken it.
        func send(_ data: Data, completion: (@Sendable () -> Void)? = nil) {
            if sealer != nil {
                wire.send(sealer!.seal(data), completion: completion)
            } else {
                wire.send(data, completion: completion)
            }
        }

        /// The message itself, opened if it must be sealed; nil when it cannot be trusted.
        /// - Parameter message: The message as received.
        /// - Returns: The message, or nil.
        func receive(_ message: WireMessage) -> WireMessage? {
            guard opener != nil else { return message.isSealed ? nil : message }
            guard case .sealed(let box) = message else { return nil }
            return try? opener!.open(box)
        }
    }

    /// - Parameters:
    ///   - advertise: publish a Bonjour service (off in tests that connect by port).
    ///   - pairing: the remotes this scope camera has paired with.
    ///   - uptime: monotonic time in seconds (tests pass their own).
    ///   - deviceName: This device's name, shown on the remotes.
    public init(deviceName: String, advertise: Bool = true, pairing: PairingStore = .pairedRemotes,
                uptime: @escaping @Sendable () -> TimeInterval = { ProcessInfo.processInfo.systemUptime }) {
        self.uptime = uptime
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

    /// Starts accepting remotes.
    public func start() {
        queue.async { [self] in
            guard !started else { return }
            started = true
            listen()
            if bluetoothEnabled { startAdvertiser() }
        }
    }

    /// Starts the network listener. If it fails, now or later (the network can go away), it is
    /// started again after a while, until `stop`.
    private func listen() {
        do {
            let l = try makeListener()
            if advertise {
                l.service = NWListener.Service(name: deviceName, type: RemoteLink.bonjourServiceType)
            }
            l.stateUpdateHandler = { [weak self, weak l] state in
                guard let self, let l, l === self.listener else { return }
                switch state {
                case .ready: self.continuation.yield(.ready(port: l.port?.rawValue ?? 0))
                case .failed(let e): self.listenerFailed(e)
                default: break
                }
            }
            l.newConnectionHandler = { [weak self] conn in
                guard let self else { return }
                self.accept(WireConnection(conn, queue: self.queue))
            }
            listener = l
            l.start(queue: queue)
        } catch {
            listenerFailed(error)
        }
    }

    /// The network listener stopped: reports it and tries again later.
    /// - Parameter error: Why.
    private func listenerFailed(_ error: any Error) {
        listener?.cancel()
        listener = nil
        continuation.yield(.failed(error.localizedDescription))
        queue.asyncAfter(deadline: .now() + limits.listenerRetry) { [weak self] in
            guard let self, self.started, self.listener == nil else { return }
            self.listen()
        }
    }

    /// Hangs up on every remote and stops accepting new ones.
    public func stop() {
        queue.async { [self] in
            started = false
            listener?.cancel()
            listener = nil
            stopAdvertiser()
            for p in peers.values {
                if p.pin != nil { continuation.yield(.pairingEnded(id: p.id)) }
                p.wire.close(nil)
            }
            peers.removeAll()
            continuation.yield(.viewersChanged(0))
        }
    }

    /// Lets remotes connect over Bluetooth LE as well as the network (while started).
    /// - Parameter enabled: Whether to accept them over Bluetooth.
    public func setBluetoothEnabled(_ enabled: Bool) {
        queue.async { [self] in
            bluetoothEnabled = enabled
            if enabled, started {
                startAdvertiser()
            } else if !enabled {
                stopAdvertiser()
            }
        }
    }

    /// Bluetooth remotes get the newest state at most this often.
    static let lowBandwidthStateInterval: TimeInterval = 0.3

    /// Sends the session state to every remote (and to remotes that connect later).
    /// - Parameter state: The state.
    public func publish(state: SessionState) {
        guard let data = try? WireCodec.encodeJSON(HostMessage.state(state)) else { return }
        queue.async { [self] in
            lastState = data
            for p in peers.values where p.greeted {
                p.pendingState = data
                flushState(p)
            }
        }
    }

    /// Sends a frame to every remote that is not still receiving the previous one.
    /// The JPEG is only encoded when at least one remote can take it; Bluetooth remotes get
    /// a smaller one (with the full size in the header, so they can scale it back).
    /// - Parameters:
    ///   - image: The frame.
    ///   - result: Its analysis, or nil.
    public func publish(frame image: LumaImage, result: AnalysisResult?) {
        queue.async { [self] in
            let ready = peers.values.filter { $0.greeted && !$0.sendingFrame }
            guard !ready.isEmpty else { return }
            frameID += 1
            let header = FrameHeader(frameID: frameID, width: image.width, height: image.height, result: result)
            guard let headerData = try? JSONEncoder().encode(header) else { return }
            var full: Data?, small: Data?
            for p in ready {
                let data: Data
                if p.wire.isLowBandwidth {
                    if small == nil, let jpeg = ImageCodec.encodeJPEG(image, quality: ImageCodec.lowBandwidthQuality,
                                                                      maxDimension: ImageCodec.lowBandwidthMaxDimension) {
                        small = WireCodec.encode(.frame(header: headerData, image: jpeg))
                    }
                    guard let small else { continue }
                    data = small
                } else {
                    if full == nil, let jpeg = ImageCodec.encodeJPEG(image) {
                        full = WireCodec.encode(.frame(header: headerData, image: jpeg))
                    }
                    guard let full else { continue }
                    data = full
                }
                p.sendingFrame = true
                p.send(data) { [weak p] in p?.sendingFrame = false } // runs on `queue`
            }
        }
    }

    // MARK: queue

    /// Starts advertising over Bluetooth, unless it already does.
    private func startAdvertiser() {
        guard advertiser == nil else { return }
        let a = BLEAdvertiser(name: deviceName, queue: queue)
        a.onLink = { [weak self] link in self?.accept(link) }
        a.onProblem = { [weak self] problem in self?.continuation.yield(.bluetoothProblem(problem)) }
        a.start()
        advertiser = a
    }

    /// Stops advertising over Bluetooth and hangs up on its remotes.
    private func stopAdvertiser() {
        advertiser?.stop()
        advertiser = nil
        continuation.yield(.bluetoothProblem(nil))
    }

    /// Sends a remote the newest state once the link has taken the one before, so that states don't
    /// pile up for a remote on a slow network. Bluetooth remotes also get a pause in between.
    /// - Parameter peer: The remote.
    private func flushState(_ peer: Peer) {
        guard !peer.sendingState, let data = peer.pendingState else { return }
        peer.pendingState = nil
        peer.sendingState = true
        peer.send(data) { [weak self, weak peer] in
            guard let self, let peer else { return }
            guard peer.wire.isLowBandwidth else {
                peer.sendingState = false
                self.flushState(peer)
                return
            }
            self.queue.asyncAfter(deadline: .now() + Self.lowBandwidthStateInterval) { [weak self, weak peer] in
                guard let self, let peer else { return }
                peer.sendingState = false
                self.flushState(peer)
            }
        }
    }

    /// Tests: adds a remote over any transport (it must call back on `queue`).
    /// - Parameter makeWire: Makes the link.
    func attach(_ makeWire: @escaping @Sendable (DispatchQueue) -> WireTransport) {
        queue.async { [self] in accept(makeWire(queue)) }
    }

    /// Takes in a new connection and greets it.
    /// - Parameter wire: The link to it.
    private func accept(_ wire: WireTransport) {
        lastPeer += 1
        let peer = Peer(wire, number: lastPeer)
        let key = ObjectIdentifier(peer)
        wire.onReady = { [weak self, weak peer] in
            guard let self, let peer else { return }
            let hello = HelloInfo(deviceName: self.deviceName, deviceID: self.pairing.localID, nonce: peer.nonce,
                                  keyShare: peer.keyAgreement.publicKey.rawRepresentation)
            if let data = try? WireCodec.encodeJSON(HostMessage.hello(hello)) { peer.wire.send(data) }
        }
        wire.onMessage = { [weak self, weak peer] raw in
            guard let self, let peer else { return }
            guard let message = peer.receive(raw) else {
                peer.wire.close("Rejected a message that was not encrypted correctly")
                return
            }
            guard case .json(let data) = message,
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
        makeRoom(limits.maxUnadmitted) { !$0.greeted }
        drop(peer, after: limits.helloTime) { !$0.greeted && $0.pin == nil }
        wire.start()
    }

    /// Hangs up on the oldest of the peers that `counts` until at most `limit` are left. The newest
    /// stays, so connections that do nothing can't keep a real remote out.
    /// - Parameters:
    ///   - limit: How many may stay. Valid range: 0 or more.
    ///   - counts: Which peers count.
    private func makeRoom(_ limit: Int, counts: (Peer) -> Bool) {
        let counted = peers.values.filter(counts).sorted { $0.number < $1.number }
        for peer in counted.dropLast(limit) { peer.wire.close("Too many devices are trying to connect") }
    }

    /// Hangs up on a peer that has not got any further after `seconds`.
    /// - Parameters:
    ///   - peer: The remote.
    ///   - seconds: How long to wait. Valid range: 0 or more.
    ///   - stuck: Whether the peer still hasn't got further.
    private func drop(_ peer: Peer, after seconds: TimeInterval, if stuck: @escaping @Sendable (Peer) -> Bool) {
        queue.asyncAfter(deadline: .now() + seconds) { [weak peer] in
            if let peer, stuck(peer) { peer.wire.close("Took too long") }
        }
    }

    private var viewerCount: Int { peers.values.filter(\.greeted).count }

    /// Admits a paired remote straight away; anything else must pair with a PIN first.
    /// - Parameters:
    ///   - peer: The remote.
    ///   - info: How it introduced itself.
    private func greet(_ peer: Peer, _ info: HelloInfo) {
        guard info.protocolVersion == RemoteLink.protocolVersion else {
            peer.wire.close("Incompatible version")
            return
        }
        guard peer.remoteID == nil, let remoteID = info.deviceID, !remoteID.isEmpty,
              let remoteKey = info.keyShare, remoteKey.count == LinkSecurity.keyShareSize else {
            peer.wire.close("Invalid hello")
            return
        }
        peer.remoteID = remoteID
        peer.remoteKey = remoteKey
        let transcript = LinkSecurity.transcript(
            hostID: pairing.localID, remoteID: remoteID, nonce: peer.nonce,
            hostKey: peer.keyAgreement.publicKey.rawRepresentation, remoteKey: remoteKey)
        peer.transcript = transcript
        if let proof = info.proof, let token = pairing.token(for: remoteID),
           LinkSecurity.verify(proof, secret: token, transcript: transcript) {
            admit(peer, secret: token, newToken: nil)
            return
        }
        guard !lockout.isPaused(at: uptime()) else {
            peer.wire.close("Too many wrong PINs. Wait a few minutes, then try again.")
            return
        }
        let pin = Pairing.newPIN()
        peer.pin = pin
        continuation.yield(.pairingRequested(PairingRequest(id: peer.id, deviceName: Pairing.displayName(info.deviceName), pin: pin)))
        makeRoom(limits.maxPairing) { $0.pin != nil }
        drop(peer, after: limits.pairingTime) { !$0.greeted }
        send(.pinRequired(attemptsLeft: peer.pinAttemptsLeft), to: peer)
    }

    /// Checks a remote's PIN. The right one pairs it; too many wrong ones end the connection.
    /// - Parameters:
    ///   - peer: The remote.
    ///   - proof: The remote's proof that it knows the PIN.
    private func checkPIN(_ peer: Peer, _ proof: Data) {
        // No PIN (never asked, already paired, or out of attempts): ignore the guess. Guesses
        // already received in the same read arrive here after the last attempt is used up.
        guard !peer.greeted, peer.pinAttemptsLeft > 0, let pin = peer.pin, let remoteID = peer.remoteID,
              let transcript = peer.transcript else { return }
        if LinkSecurity.verify(proof, secret: Data(pin.utf8), transcript: transcript) {
            peer.pin = nil
            lockout.paired()
            continuation.yield(.pairingEnded(id: peer.id))
            let token = Pairing.randomBytes(32)
            admit(peer, secret: Data(pin.utf8), newToken: token) // the token travels encrypted
            if peer.greeted { pairing.setToken(token, for: remoteID) }
        } else {
            let pauses = lockout.wrongGuess(at: uptime())
            peer.pinAttemptsLeft = pauses ? 0 : peer.pinAttemptsLeft - 1
            if pauses { // nobody else may guess on either
                for other in peers.values where other !== peer && other.pin != nil { other.wire.close("Too many wrong PINs") }
            }
            guard let data = try? WireCodec.encodeJSON(HostMessage.pinRequired(attemptsLeft: peer.pinAttemptsLeft)) else { return }
            if peer.pinAttemptsLeft > 0 {
                peer.wire.send(data)
            } else {
                // Out of attempts: forget the PIN at once, so no later guess on this connection
                // is checked, then tell the remote why before hanging up.
                peer.pin = nil
                continuation.yield(.pairingEnded(id: peer.id))
                peer.wire.send(data) { [weak peer] in peer?.wire.close("Wrong PIN") }
            }
        }
    }

    /// Switches the connection to encryption, keyed by `secret` (token or PIN), and welcomes the remote.
    /// - Parameters:
    ///   - peer: The remote.
    ///   - secret: The token or the PIN's digits.
    ///   - newToken: The token of a remote that has just been paired, or nil.
    private func admit(_ peer: Peer, secret: Data, newToken: Data?) {
        guard let transcript = peer.transcript, let remoteKey = peer.remoteKey,
              let keys = try? LinkSecurity.keys(privateKey: peer.keyAgreement, peerKey: remoteKey, secret: secret,
                                                transcript: transcript, isHost: true) else {
            peer.wire.close("Could not set up encryption")
            return
        }
        peer.sealer = keys.seal
        peer.opener = keys.open
        peer.greeted = true
        send(.welcome(token: newToken), to: peer)
        if let s = lastState { peer.send(s) }
        continuation.yield(.viewersChanged(viewerCount))
    }

    /// Sends a message to every connected remote.
    /// - Parameter message: The message.
    public func broadcast(_ message: HostMessage) {
        guard let data = try? WireCodec.encodeJSON(message) else { return }
        queue.async { [self] in
            for p in peers.values where p.greeted { p.send(data) }
        }
    }

    /// Sends a message to one remote.
    /// - Parameters:
    ///   - message: The message.
    ///   - peer: The remote.
    private func send(_ message: HostMessage, to peer: Peer) {
        if let data = try? WireCodec.encodeJSON(message) { peer.send(data) }
    }
}
