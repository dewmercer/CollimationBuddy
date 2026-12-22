import CollimationCore
import CryptoKit
import Foundation
import Network

/// A scope camera found on the network (Bonjour) or over Bluetooth LE.
public struct DiscoveredHost: Identifiable, Hashable, @unchecked Sendable {
    public enum Route: Hashable {
        case network(NWEndpoint)
        case bluetooth(UUID)
    }

    public let name: String
    public let route: Route

    /// Stable across launches for the same scope camera and route.
    public var id: String {
        switch route {
        case .network: "net:\(name)"
        case .bluetooth(let uuid): "ble:\(uuid.uuidString)"
        }
    }

    public var isBluetooth: Bool {
        if case .bluetooth = route { true } else { false }
    }

    public init(name: String, endpoint: NWEndpoint) {
        self.name = name
        route = .network(endpoint)
    }

    public init(name: String, bluetoothID: UUID) {
        self.name = name
        route = .bluetooth(bluetoothID)
    }

    /// For tests and manual connections.
    public static func local(port: UInt16, name: String = "localhost") -> DiscoveredHost {
        DiscoveredHost(name: name, endpoint: .hostPort(host: "127.0.0.1", port: NWEndpoint.Port(rawValue: port)!))
    }
}

/// Finds scope cameras advertised over Bonjour.
public final class RemoteBrowser: @unchecked Sendable {
    public let hosts: AsyncStream<[DiscoveredHost]>
    private let continuation: AsyncStream<[DiscoveredHost]>.Continuation
    private let queue = DispatchQueue(label: "RemoteBrowser")
    private var browser: NWBrowser?
    /// Seconds before the search is started again after it failed. Valid range: above 0.
    private static let retryDelay: TimeInterval = 5

    public init() {
        (hosts, continuation) = AsyncStream.makeStream(of: [DiscoveredHost].self, bufferingPolicy: .bufferingNewest(1))
    }

    public func start() {
        queue.async { [self] in
            guard browser == nil else { return }
            let b = NWBrowser(for: .bonjour(type: RemoteLink.bonjourServiceType, domain: nil), using: RemoteLink.parameters())
            b.browseResultsChangedHandler = { [weak self] results, _ in
                let found = results.compactMap { r -> DiscoveredHost? in
                    if case .service(let name, _, _, _) = r.endpoint { return DiscoveredHost(name: name, endpoint: r.endpoint) }
                    return nil
                }
                self?.continuation.yield(found.sorted { $0.name < $1.name })
            }
            // The search ends for good when the network service restarts, for one; start a new one.
            b.stateUpdateHandler = { [weak self, weak b] state in
                guard case .failed = state, let self, let b, self.browser === b else { return }
                b.cancel()
                self.continuation.yield([])
                self.queue.asyncAfter(deadline: .now() + Self.retryDelay) { [weak self, weak b] in
                    guard let self, let b, self.browser === b else { return } // stopped meanwhile
                    self.browser = nil
                    self.start()
                }
            }
            b.start(queue: queue)
            browser = b
        }
    }

    public func stop() {
        queue.async { [self] in
            browser?.cancel()
            browser = nil
        }
    }
}

/// A remote's connection to one scope camera.
public final class RemoteClient: @unchecked Sendable {
    public enum Event: Sendable {
        /// The scope camera is new to this remote: ask the user for the PIN it shows.
        case pinRequired(attemptsLeft: Int)
        case connected(HelloInfo, LinkKind)
        case state(SessionState)
        case frame(LumaImage, FrameHeader)
        case history(UUID, [SessionLogEntry])
        case historyPicture(UUID, after: Bool, Data?)
        case disconnected(String?)
    }

    public static let wrongPINReason = "Wrong PIN. Wait half a minute, then try again to get a new PIN on the scope camera."

    public let events: AsyncStream<Event>
    private let continuation: AsyncStream<Event>.Continuation
    private let queue = DispatchQueue(label: "RemoteClient", qos: .userInitiated)
    private let wire: WireTransport
    private let deviceName: String
    private let pairing: PairingStore
    // queue only
    private var hostHello: HelloInfo?
    private var pinFailed = false
    // Encryption (see `LinkSecurity`)
    private let keyAgreement = Curve25519.KeyAgreement.PrivateKey()
    private var transcript: Data?
    /// The token or PIN last proven: the scope camera's first sealed message must open with it.
    private var provenSecret: Data?
    private var sealer: LinkSealer?
    private var opener: LinkOpener?

    /// - Parameter pairing: the scope cameras this remote has paired with.
    public init(host: DiscoveredHost, deviceName: String, pairing: PairingStore = .pairedHosts) {
        self.deviceName = deviceName
        self.pairing = pairing
        switch host.route {
        case .network(let endpoint):
            wire = WireConnection(NWConnection(to: endpoint, using: RemoteLink.parameters()), queue: queue)
        case .bluetooth(let id):
            wire = BLEClientLink(peripheralID: id, queue: queue)
        }
        (events, continuation) = AsyncStream.makeStream(of: Event.self, bufferingPolicy: .unbounded)
    }

    /// Tests: a client over any transport (it must call back on the given queue).
    init(deviceName: String, pairing: PairingStore, transport makeWire: (DispatchQueue) -> WireTransport) {
        self.deviceName = deviceName
        self.pairing = pairing
        wire = makeWire(queue)
        (events, continuation) = AsyncStream.makeStream(of: Event.self, bufferingPolicy: .unbounded)
    }

    public func start() {
        queue.async { [self] in
            // The scope camera speaks first; we answer its hello in `handle`.
            wire.onMessage = { [weak self] m in self?.handle(m) }
            wire.onClose = { [weak self] reason in
                guard let self else { return }
                self.continuation.yield(.disconnected(self.pinFailed ? Self.wrongPINReason : reason))
                self.continuation.finish()
            }
            wire.start()
        }
    }

    /// Sends a command once admitted (the scope camera ignores commands before then).
    public func send(_ command: RemoteCommand) {
        guard let data = try? WireCodec.encodeJSON(command) else { return }
        queue.async { [self] in
            guard sealer != nil else { return }
            wire.send(sealer!.seal(data))
        }
    }

    /// Sends the PIN shown on the scope camera (as a proof; the PIN itself is not sent).
    public func submitPIN(_ pin: String) {
        queue.async { [self] in
            guard let transcript, sealer == nil else { return }
            let secret = Data(Pairing.normalizedPIN(pin).utf8)
            provenSecret = secret
            let proof = LinkSecurity.proof(secret: secret, transcript: transcript)
            if let data = try? WireCodec.encodeJSON(RemoteCommand.pairingPIN(proof: proof)) { wire.send(data) }
        }
    }

    public func cancel() {
        queue.async { [self] in wire.close(nil) }
    }

    private func handle(_ raw: WireMessage) {
        guard let m = unseal(raw) else {
            wire.close("Could not verify the scope camera. Remove the pairing on the scope camera (Settings › Forget Paired Devices), then pair again.")
            return
        }
        switch m {
        case .json(let data):
            guard let msg = try? JSONDecoder().decode(HostMessage.self, from: data) else { return }
            switch msg {
            case .hello(let info):
                guard info.protocolVersion == RemoteLink.protocolVersion, let hostID = info.deviceID, let nonce = info.nonce,
                      let hostKey = info.keyShare, hostKey.count == LinkSecurity.keyShareSize else {
                    wire.close("The scope camera runs a different version of Collimation Buddy. Update both devices.")
                    return
                }
                guard hostHello == nil else { return }
                hostHello = info
                let myKey = keyAgreement.publicKey.rawRepresentation
                let transcript = LinkSecurity.transcript(hostID: hostID, remoteID: pairing.localID, nonce: nonce,
                                                         hostKey: hostKey, remoteKey: myKey)
                self.transcript = transcript
                let token = pairing.token(for: hostID)
                provenSecret = token
                let proof = token.map { LinkSecurity.proof(secret: $0, transcript: transcript) }
                let reply = HelloInfo(deviceName: deviceName, deviceID: pairing.localID, proof: proof, keyShare: myKey)
                if let data = try? WireCodec.encodeJSON(RemoteCommand.hello(reply)) { wire.send(data) }
            case .pinRequired(let attemptsLeft):
                // Any token we had was not accepted (e.g. the scope camera forgot us). The token
                // is kept: this message is unauthenticated, and erasing it would let anyone in
                // the middle force PIN pairing. A successful pairing's welcome replaces it.
                guard sealer == nil else { return }
                if attemptsLeft > 0 {
                    continuation.yield(.pinRequired(attemptsLeft: attemptsLeft))
                } else {
                    pinFailed = true // the scope camera hangs up next
                }
            case .welcome(let token):
                guard sealer != nil else { return } // only believed when encrypted
                guard let hello = hostHello, let hostID = hello.deviceID else { return }
                if let token { pairing.setToken(token, for: hostID) }
                continuation.yield(.connected(hello, wire.linkKind))
            case .state(let s):
                guard sealer != nil else { return } // only believed when encrypted
                continuation.yield(.state(s))
            case .history(let profileID, let entries):
                guard sealer != nil else { return }
                continuation.yield(.history(profileID, entries))
            case .historyPicture(let id, let after, let jpeg):
                guard sealer != nil else { return }
                continuation.yield(.historyPicture(id, after: after, jpeg))
            }
        case .frame(let headerData, let jpeg):
            // Only from a scope camera that has proved itself (frames arrive sealed).
            guard sealer != nil, let header = try? JSONDecoder().decode(FrameHeader.self, from: headerData),
                  // Bluetooth frames arrive smaller; restore the camera's size so overlays line up.
                  let image = ImageCodec.decodeJPEG(jpeg, width: header.width, height: header.height) else { return }
            continuation.yield(.frame(image, header))
        case .sealed:
            break // opened in `unseal`
        }
    }

    /// Before the scope camera admits us, messages arrive in the clear; its first sealed message
    /// (the welcome) switches the connection to encryption, and only sealed ones count after.
    private func unseal(_ m: WireMessage) -> WireMessage? {
        if opener != nil {
            guard case .sealed(let box) = m else { return nil }
            return try? opener!.open(box)
        }
        guard case .sealed(let box) = m else { return m }
        guard let hello = hostHello, let hostKey = hello.keyShare, let transcript, let secret = provenSecret,
              var keys = try? LinkSecurity.keys(privateKey: keyAgreement, peerKey: hostKey, secret: secret,
                                                transcript: transcript, isHost: false),
              let opened = try? keys.open.open(box) else { return nil }
        sealer = keys.seal
        opener = keys.open
        return opened
    }
}
