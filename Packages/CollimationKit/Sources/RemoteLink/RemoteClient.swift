import CollimationCore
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
        case disconnected(String?)
    }

    public static let wrongPINReason = "Wrong PIN. Try again to get a new PIN on the scope camera."

    public let events: AsyncStream<Event>
    private let continuation: AsyncStream<Event>.Continuation
    private let queue = DispatchQueue(label: "RemoteClient", qos: .userInitiated)
    private let wire: WireTransport
    private let deviceName: String
    private let pairing: PairingStore
    // queue only
    private var hostHello: HelloInfo?
    private var pinFailed = false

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

    public func send(_ command: RemoteCommand) {
        guard let data = try? WireCodec.encodeJSON(command) else { return }
        queue.async { [self] in wire.send(data) }
    }

    /// Sends the PIN shown on the scope camera (as a proof; the PIN itself is not sent).
    public func submitPIN(_ pin: String) {
        queue.async { [self] in
            guard let nonce = hostHello?.nonce else { return }
            let proof = Pairing.proof(secret: Data(Pairing.normalizedPIN(pin).utf8), nonce: nonce)
            if let data = try? WireCodec.encodeJSON(RemoteCommand.pairingPIN(proof: proof)) { wire.send(data) }
        }
    }

    public func cancel() {
        queue.async { [self] in wire.close(nil) }
    }

    private func handle(_ m: WireMessage) {
        switch m {
        case .json(let data):
            guard let msg = try? JSONDecoder().decode(HostMessage.self, from: data) else { return }
            switch msg {
            case .hello(let info):
                guard info.protocolVersion == RemoteLink.protocolVersion, let hostID = info.deviceID, let nonce = info.nonce else {
                    wire.close("The scope camera runs a different version of Collimation Buddy. Update both devices.")
                    return
                }
                hostHello = info
                let proof = pairing.token(for: hostID).map { Pairing.proof(secret: $0, nonce: nonce) }
                let reply = HelloInfo(deviceName: deviceName, deviceID: pairing.localID, proof: proof)
                if let data = try? WireCodec.encodeJSON(RemoteCommand.hello(reply)) { wire.send(data) }
            case .pinRequired(let attemptsLeft):
                // Any token we had was not accepted (e.g. the scope camera forgot us).
                if let hostID = hostHello?.deviceID { pairing.setToken(nil, for: hostID) }
                if attemptsLeft > 0 {
                    continuation.yield(.pinRequired(attemptsLeft: attemptsLeft))
                } else {
                    pinFailed = true // the scope camera hangs up next
                }
            case .welcome(let token):
                guard let hello = hostHello, let hostID = hello.deviceID else { return }
                if let token { pairing.setToken(token, for: hostID) }
                continuation.yield(.connected(hello, wire.linkKind))
            case .state(let s):
                continuation.yield(.state(s))
            }
        case .frame(let headerData, let jpeg):
            guard let header = try? JSONDecoder().decode(FrameHeader.self, from: headerData),
                  // Bluetooth frames arrive smaller; restore the camera's size so overlays line up.
                  let image = ImageCodec.decodeJPEG(jpeg, width: header.width, height: header.height) else { return }
            continuation.yield(.frame(image, header))
        }
    }
}
