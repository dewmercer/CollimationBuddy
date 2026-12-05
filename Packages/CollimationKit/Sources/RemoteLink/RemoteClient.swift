import CollimationCore
import Foundation
import Network

/// A scope camera found on the network.
public struct DiscoveredHost: Identifiable, Hashable, @unchecked Sendable {
    public let name: String
    public let endpoint: NWEndpoint
    public var id: String { name }

    public init(name: String, endpoint: NWEndpoint) {
        self.name = name
        self.endpoint = endpoint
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
        case connected(HelloInfo)
        case state(SessionState)
        case frame(LumaImage, FrameHeader)
        case disconnected(String?)
    }

    public let events: AsyncStream<Event>
    private let continuation: AsyncStream<Event>.Continuation
    private let queue = DispatchQueue(label: "RemoteClient", qos: .userInitiated)
    private let wire: WireConnection
    private let deviceName: String

    public init(host: DiscoveredHost, deviceName: String) {
        self.deviceName = deviceName
        wire = WireConnection(NWConnection(to: host.endpoint, using: RemoteLink.parameters()), queue: queue)
        (events, continuation) = AsyncStream.makeStream(of: Event.self, bufferingPolicy: .unbounded)
    }

    public func start() {
        queue.async { [self] in
            wire.onReady = { [weak self] in
                guard let self, let hello = try? WireCodec.encodeJSON(RemoteCommand.hello(HelloInfo(deviceName: self.deviceName))) else { return }
                self.wire.send(hello)
            }
            wire.onMessage = { [weak self] m in self?.handle(m) }
            wire.onClose = { [weak self] reason in
                self?.continuation.yield(.disconnected(reason))
                self?.continuation.finish()
            }
            wire.start()
        }
    }

    public func send(_ command: RemoteCommand) {
        guard let data = try? WireCodec.encodeJSON(command) else { return }
        queue.async { [self] in wire.send(data) }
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
                guard info.protocolVersion == RemoteLink.protocolVersion else {
                    wire.close("The scope camera runs a different version of Collimation Buddy. Update both devices.")
                    return
                }
                continuation.yield(.connected(info))
            case .state(let s):
                continuation.yield(.state(s))
            }
        case .frame(let headerData, let jpeg):
            guard let header = try? JSONDecoder().decode(FrameHeader.self, from: headerData),
                  let image = ImageCodec.decodeJPEG(jpeg) else { return }
            continuation.yield(.frame(image, header))
        }
    }
}
