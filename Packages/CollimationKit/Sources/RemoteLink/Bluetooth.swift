// Packages/CollimationKit/Sources/RemoteLink/Bluetooth.swift
//
// Purpose:
//   The remote link over Bluetooth LE: the service the scope camera advertises, the packets messages
//   are cut into, and the two sides' connections. An L2CAP channel is used when it can be opened,
//   GATT otherwise.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

@preconcurrency import CoreBluetooth
import Foundation

/// Bluetooth LE transport. The scope camera is a GATT peripheral with one service. A remote
/// reads the `psm` characteristic and opens an L2CAP channel: a plain byte stream, much faster
/// than GATT. If that fails it falls back to GATT: it subscribes to `toRemote` and writes to
/// `toHost`, with the byte stream cut into packets (see `BLEFraming`). Either way the bytes
/// are the same as over TCP.
enum BLE {
    /// The Bluetooth service that scope cameras advertise.
    static let service = CBUUID(string: "D457472F-CAE8-4A7B-9C45-D1B3F2CAF924")
    /// Scope camera → remote (notify).
    static let toRemote = CBUUID(string: "AF77F52A-A39A-4DC1-8789-BA4A7D1E146E")
    /// Remote → scope camera (write).
    static let toHost = CBUUID(string: "66880927-E2F7-41C7-92E0-C0DB24AB0C24")
    /// The L2CAP channel's PSM, UInt16 little-endian (Apple's standard characteristic for it).
    static let psm = CBUUID(string: CBUUIDL2CAPPSMCharacteristicString)

    /// A channel number as the bytes that remotes read.
    /// - Parameter psm: The channel number.
    /// - Returns: Two bytes, lowest first.
    static func encodePSM(_ psm: CBL2CAPPSM) -> Data { Data([UInt8(psm & 0xFF), UInt8(psm >> 8)]) }

    /// The channel number from the bytes read.
    /// - Parameter data: The bytes, or nil when nothing was read.
    /// - Returns: The number, or nil when the bytes aren't one.
    static func decodePSM(_ data: Data?) -> CBL2CAPPSM? {
        guard let data, data.count == 2 else { return nil }
        let v = CBL2CAPPSM(data[data.startIndex]) | CBL2CAPPSM(data[data.startIndex + 1]) << 8
        return v == 0 ? nil : v
    }

    /// Shown when Bluetooth cannot be used; nil when it can (or is still starting).
    /// - Parameter state: The Bluetooth state.
    /// - Returns: A text for the user, or nil.
    static func problem(_ state: CBManagerState) -> String? {
        switch state {
        case .poweredOff: "Bluetooth is off."
        case .unauthorized: "Bluetooth is not allowed for Collimation Buddy. Allow it in Settings › Privacy & Security › Bluetooth."
        case .unsupported: "This device does not support Bluetooth LE."
        default: nil
        }
    }
}

/// Each packet starts with a type byte: data (a slice of the byte stream) or close (with an
/// optional UTF-8 reason), so either side can hang up even when the BLE link stays up.
enum BLEFraming {
    enum Packet: Equatable {
        case data(Data)
        case close(String?)
    }

    /// First byte of a packet that carries part of a message.
    private static let dataType: UInt8 = 0
    /// First byte of a packet that ends the link.
    private static let closeType: UInt8 = 1

    /// Splits `data` into packets of at most `maxLength` bytes.
    /// - Parameters:
    ///   - data: The bytes to send.
    ///   - maxLength: The packet size, including the type byte. Valid range: 2 or more.
    /// - Returns: The packets, in order.
    static func packets(for data: Data, maxLength: Int) -> [Data] {
        let chunk = max(1, maxLength - 1)
        var out: [Data] = []
        out.reserveCapacity(data.count / chunk + 1)
        var i = data.startIndex
        while i < data.endIndex {
            let end = min(i + chunk, data.endIndex)
            var p = Data([dataType])
            p.append(data[i..<end])
            out.append(p)
            i = end
        }
        return out
    }

    /// The packet that asks the remote to hang up.
    /// - Parameters:
    ///   - reason: Why, for the user, or nil when there is nothing to tell.
    ///   - maxLength: The packet size. Valid range: 1 or more; a longer reason is cut off.
    /// - Returns: The packet.
    static func closePacket(_ reason: String?, maxLength: Int) -> Data {
        var p = Data([closeType])
        if let reason { p.append(Data(reason.utf8).prefix(max(0, maxLength - 1))) }
        return p
    }

    /// Reads a packet.
    /// - Parameter packet: The packet.
    /// - Returns: What it holds, or nil when it isn't a known kind.
    static func parse(_ packet: Data) -> Packet? {
        guard let type = packet.first else { return nil }
        let body = packet.dropFirst()
        switch type {
        case dataType: return .data(Data(body))
        case closeType: return .close(body.isEmpty ? nil : String(decoding: body, as: UTF8.self))
        default: return nil
        }
    }
}

/// Packets waiting for the radio; a message's completion runs when its last packet is accepted.
private struct Outbox {
    private var packets: [(Data, (@Sendable () -> Void)?)] = []
    private var head = 0

    var isEmpty: Bool { head == packets.count }

    /// Adds packets to the end of the queue.
    /// - Parameters:
    ///   - list: The packets.
    ///   - completion: Called once the last of them is handed over; at once when there are none.
    mutating func append(_ list: [Data], completion: (@Sendable () -> Void)?) {
        for (k, p) in list.enumerated() { packets.append((p, k == list.count - 1 ? completion : nil)) }
        if list.isEmpty { completion?() }
    }

    /// Hands packets to `write` until it refuses one.
    /// - Parameter write: Hands over a packet; returns false when it can't take it now.
    mutating func drain(_ write: (Data) -> Bool) {
        while head < packets.count {
            guard write(packets[head].0) else { break }
            let done = packets[head].1
            head += 1
            done?()
        }
        if head == packets.count {
            packets.removeAll(keepingCapacity: true)
            head = 0
        }
    }

    /// Drops all packets; their completions are not called.
    mutating func removeAll() {
        packets.removeAll()
        head = 0
    }
}

// MARK: - Scope camera (peripheral)

/// Advertises the scope camera over Bluetooth LE and turns each remote that opens an L2CAP
/// channel (or subscribes over GATT) into a link. All callbacks run on `queue`.
final class BLEAdvertiser: NSObject, CBPeripheralManagerDelegate, @unchecked Sendable {
    var onLink: ((WireTransport) -> Void)?
    /// A reason Bluetooth cannot be used, or nil.
    var onProblem: ((String?) -> Void)?

    private let name: String
    private let queue: DispatchQueue
    private var manager: CBPeripheralManager?
    private var toRemote: CBMutableCharacteristic?
    private var links: [UUID: BLEServerLink] = [:]
    /// L2CAP links opened by remotes, held weakly (each link lives as long as its connection),
    /// so turning Bluetooth remotes off can close them as well as the GATT links.
    private var l2capLinks: [WeakL2CAPLink] = []
    /// Published L2CAP channel, nil until published (remotes use GATT meanwhile).
    private var psm: CBL2CAPPSM?

    /// An advertiser that isn't started.
    /// - Parameters:
    ///   - name: The name shown to remotes.
    ///   - queue: The queue everything runs on.
    init(name: String, queue: DispatchQueue) {
        self.name = name
        self.queue = queue
    }

    /// Turns Bluetooth on for remotes. It advertises once the radio is ready.
    func start() {
        guard manager == nil else { return }
        manager = CBPeripheralManager(delegate: self, queue: queue)
    }

    /// Hangs up on every remote and stops advertising.
    func stop() {
        for link in links.values { link.peerGone(nil) }
        links.removeAll()
        closeL2CAPLinks("Bluetooth remotes were turned off")
        if let psm { manager?.unpublishL2CAPChannel(psm) }
        psm = nil
        manager?.stopAdvertising()
        manager?.removeAllServices()
        manager?.delegate = nil
        manager = nil
        toRemote = nil
    }

    /// Queues a packet for one remote; false when the radio's queue is full (retried on ready).
    /// - Parameters:
    ///   - packet: The packet.
    ///   - central: The remote.
    /// - Returns: Whether the radio took it.
    func update(_ packet: Data, for central: CBCentral) -> Bool {
        guard let manager, let toRemote else { return false }
        return manager.updateValue(packet, for: toRemote, onSubscribedCentrals: [central])
    }

    /// Forgets a link that has ended.
    /// - Parameter link: The link.
    func finished(_ link: BLEServerLink) {
        if links[link.central.identifier] === link { links[link.central.identifier] = nil }
    }

    /// Bluetooth was turned on or off: offers the service, or ends every link.
    /// - Parameter peripheral: The Bluetooth manager or device that reports.
    func peripheralManagerDidUpdateState(_ peripheral: CBPeripheralManager) {
        onProblem?(BLE.problem(peripheral.state))
        guard peripheral.state == .poweredOn else {
            for link in links.values { link.peerGone(BLE.problem(peripheral.state) ?? "Bluetooth unavailable") }
            links.removeAll()
            closeL2CAPLinks(BLE.problem(peripheral.state) ?? "Bluetooth unavailable")
            toRemote = nil
            psm = nil
            return
        }
        guard toRemote == nil else { return }
        peripheral.publishL2CAPChannel(withEncryption: false)
        let out = CBMutableCharacteristic(type: BLE.toRemote, properties: [.notify], value: nil, permissions: [.readable])
        let incoming = CBMutableCharacteristic(type: BLE.toHost, properties: [.write, .writeWithoutResponse],
                                               value: nil, permissions: [.writeable])
        let psmChar = CBMutableCharacteristic(type: BLE.psm, properties: [.read], value: nil, permissions: [.readable])
        let service = CBMutableService(type: BLE.service, primary: true)
        service.characteristics = [out, incoming, psmChar]
        toRemote = out
        peripheral.removeAllServices()
        peripheral.add(service)
    }

    /// The service was added, or couldn't be: starts advertising.
    /// - Parameters:
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - service: The service it is about.
    ///   - error: What went wrong, or nil.
    func peripheralManager(_ peripheral: CBPeripheralManager, didAdd service: CBService, error: Error?) {
        if let error {
            onProblem?("Bluetooth: \(error.localizedDescription)")
            return
        }
        peripheral.startAdvertising([
            CBAdvertisementDataLocalNameKey: name,
            CBAdvertisementDataServiceUUIDsKey: [BLE.service],
        ])
    }

    /// A remote is ready to receive: makes a link for it.
    /// - Parameters:
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - central: The Bluetooth manager or remote that reports.
    ///   - characteristic: The characteristic it is about.
    func peripheralManager(_ peripheral: CBPeripheralManager, central: CBCentral, didSubscribeTo characteristic: CBCharacteristic) {
        guard characteristic.uuid == BLE.toRemote else { return }
        links[central.identifier]?.peerGone(nil) // a stale link from the same remote
        let link = BLEServerLink(central: central, advertiser: self, queue: queue)
        links[central.identifier] = link
        peripheral.setDesiredConnectionLatency(.low, for: central)
        onLink?(link)
    }

    /// A remote stopped receiving: ends its link.
    /// - Parameters:
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - central: The Bluetooth manager or remote that reports.
    ///   - characteristic: The characteristic it is about.
    func peripheralManager(_ peripheral: CBPeripheralManager, central: CBCentral, didUnsubscribeFrom characteristic: CBCharacteristic) {
        guard characteristic.uuid == BLE.toRemote, let link = links.removeValue(forKey: central.identifier) else { return }
        link.peerGone(nil)
    }

    /// Remotes sent packets: passes them to their links.
    /// - Parameters:
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - requests: The packets, each with its sender.
    func peripheralManager(_ peripheral: CBPeripheralManager, didReceiveWrite requests: [CBATTRequest]) {
        for r in requests where r.characteristic.uuid == BLE.toHost {
            if let value = r.value { links[r.central.identifier]?.receive(value) }
        }
        if let first = requests.first { peripheral.respond(to: first, withResult: .success) }
    }

    /// The radio can take packets again: sends what is waiting.
    /// - Parameter peripheral: The Bluetooth manager or device that reports.
    func peripheralManagerIsReady(toUpdateSubscribers peripheral: CBPeripheralManager) {
        for link in Array(links.values) { link.flush() }
    }

    // MARK: L2CAP

    /// The L2CAP channel was offered, or couldn't be.
    /// - Parameters:
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - PSM: The channel's number.
    ///   - error: What went wrong, or nil.
    func peripheralManager(_ peripheral: CBPeripheralManager, didPublishL2CAPChannel PSM: CBL2CAPPSM, error: Error?) {
        psm = error == nil ? PSM : nil // on failure remotes use GATT
    }

    /// A remote asks for the channel's number.
    /// - Parameters:
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - request: The question to answer.
    func peripheralManager(_ peripheral: CBPeripheralManager, didReceiveRead request: CBATTRequest) {
        guard request.characteristic.uuid == BLE.psm, let psm else {
            peripheral.respond(to: request, withResult: .attributeNotFound)
            return
        }
        let value = BLE.encodePSM(psm)
        guard request.offset <= value.count else {
            peripheral.respond(to: request, withResult: .invalidOffset)
            return
        }
        request.value = value.subdata(in: request.offset..<value.count)
        peripheral.respond(to: request, withResult: .success)
    }

    /// A remote opened the L2CAP channel: makes a link that uses it.
    /// - Parameters:
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - channel: The opened channel, or nil when it failed.
    ///   - error: What went wrong, or nil.
    func peripheralManager(_ peripheral: CBPeripheralManager, didOpen channel: CBL2CAPChannel?, error: Error?) {
        guard let channel, error == nil, let input = channel.inputStream, let output = channel.outputStream else { return }
        if let central = channel.peer as? CBCentral {
            peripheral.setDesiredConnectionLatency(.low, for: central)
        }
        let stream = L2CAPStream(input: input, output: output, owner: channel, queue: queue)
        let link = L2CAPLink(stream: stream, queue: queue)
        l2capLinks.removeAll { $0.link == nil }
        l2capLinks.append(WeakL2CAPLink(link: link))
        onLink?(link)
    }

    /// Closes every L2CAP link still open.
    /// - Parameter reason: Why, as shown to the remote's user.
    private func closeL2CAPLinks(_ reason: String) {
        let open = l2capLinks.compactMap(\.link)
        l2capLinks.removeAll()
        for link in open { link.close(reason) }
    }
}

/// A weak reference to an L2CAP link, for `BLEAdvertiser.l2capLinks`.
private struct WeakL2CAPLink {
    weak var link: L2CAPLink?
}

/// The scope camera's end of one remote's Bluetooth link.
final class BLEServerLink: WireTransport, @unchecked Sendable {
    let isLowBandwidth = true
    let linkKind = LinkKind.gatt
    let central: CBCentral
    var onReady: (() -> Void)?
    var onMessage: ((WireMessage) -> Void)?
    var onClose: ((String?) -> Void)?

    private weak var advertiser: BLEAdvertiser?
    private let queue: DispatchQueue
    private var reader = WireReader()
    private var outbox = Outbox()
    private var closed = false    // no more callbacks
    private var finished = false  // nothing more to send

    /// The scope camera's side of a link over GATT.
    /// - Parameters:
    ///   - central: The remote.
    ///   - advertiser: Sends the packets.
    ///   - queue: The queue everything runs on.
    init(central: CBCentral, advertiser: BLEAdvertiser, queue: DispatchQueue) {
        self.central = central
        self.advertiser = advertiser
        self.queue = queue
    }

    private var maxLength: Int { central.maximumUpdateValueLength }

    /// Reports that the link is ready.
    func start() {
        queue.async { [self] in onReady?() } // already subscribed
    }

    /// Sends a message; does nothing once closed.
    /// - Parameters:
    ///   - data: The encoded message.
    ///   - completion: Called once the last packet is handed to the radio.
    func send(_ data: Data, completion: (@Sendable () -> Void)?) {
        guard !closed else { return }
        outbox.append(BLEFraming.packets(for: data, maxLength: maxLength), completion: completion)
        flush()
    }

    /// Tells the remote to hang up (it owns the connection), then stops.
    /// - Parameter reason: Why, for the user, or nil when there is nothing to tell.
    func close(_ reason: String?) {
        guard !closed else { return }
        closed = true
        outbox.append([BLEFraming.closePacket(reason, maxLength: maxLength)], completion: nil)
        flush()
        finishCallbacks(reason)
    }

    /// The remote went away: drop everything.
    /// - Parameter reason: Why, for the user, or nil when there is nothing to tell.
    func peerGone(_ reason: String?) {
        finished = true
        outbox.removeAll()
        guard !closed else { return }
        closed = true
        finishCallbacks(reason)
    }

    /// Handles a packet from the remote. A message that can't be read ends the link.
    /// - Parameter packet: The packet.
    func receive(_ packet: Data) {
        guard !closed else { return }
        switch BLEFraming.parse(packet) {
        case .data(let bytes):
            do {
                for m in try reader.append(bytes) {
                    onMessage?(m)
                    if closed { return }
                }
            } catch {
                close("Received malformed data")
            }
        case .close(let reason):
            peerGone(reason)
            advertiser?.finished(self)
        case nil:
            break
        }
    }

    /// Sends as many waiting packets as the radio takes, and ends the link once a closing one has gone.
    func flush() {
        guard !finished, let advertiser else { return }
        outbox.drain { advertiser.update($0, for: central) }
        if closed, outbox.isEmpty {
            finished = true
            advertiser.finished(self)
        }
    }

    /// Reports that the link has ended, once, and drops the callbacks.
    /// - Parameter reason: Why, for the user, or nil when there is nothing to tell.
    private func finishCallbacks(_ reason: String?) {
        let cb = onClose
        onReady = nil
        onMessage = nil
        onClose = nil
        cb?(reason)
    }
}

// MARK: - Remote (central)

/// Finds scope cameras advertising over Bluetooth LE.
public final class BluetoothBrowser: NSObject, CBCentralManagerDelegate, @unchecked Sendable {
    public struct Snapshot: Sendable, Equatable {
        public var hosts: [DiscoveredHost]
        /// Why nothing can be found (Bluetooth off or not allowed), or nil.
        public var problem: String?
    }

    /// True for a disconnect reason that retrying will not fix (Bluetooth off, not allowed, unsupported).
    /// - Parameter reason: Why, for the user, or nil when there is nothing to tell.
    /// - Returns: True when retrying is pointless.
    public static func isPermanentProblem(_ reason: String?) -> Bool {
        guard let reason else { return false }
        return [CBManagerState.poweredOff, .unauthorized, .unsupported].contains { BLE.problem($0) == reason }
    }

    public let snapshots: AsyncStream<Snapshot>
    private let continuation: AsyncStream<Snapshot>.Continuation
    private let queue = DispatchQueue(label: "BluetoothBrowser")
    private var central: CBCentralManager?
    private var seen: [UUID: (name: String, lastSeen: Date)] = [:]
    private var problem: String?
    private var lastSent: Snapshot?
    private var pruneTimer: DispatchSourceTimer?
    /// A scope camera that stops advertising disappears from the list after this long.
    static let staleAfter: TimeInterval = 8

    /// A browser that isn't started.
    public override init() {
        (snapshots, continuation) = AsyncStream.makeStream(of: Snapshot.self, bufferingPolicy: .bufferingNewest(1))
        super.init()
    }

    /// Starts looking for scope cameras.
    public func start() {
        queue.async { [self] in
            guard central == nil else { return }
            central = CBCentralManager(delegate: self, queue: queue)
            let t = DispatchSource.makeTimerSource(queue: queue)
            t.schedule(deadline: .now() + 2, repeating: 2)
            t.setEventHandler { [weak self] in self?.prune() }
            t.resume()
            pruneTimer = t
        }
    }

    /// Stops looking.
    public func stop() {
        queue.async { [self] in
            pruneTimer?.cancel()
            pruneTimer = nil
            if central?.state == .poweredOn { central?.stopScan() }
            central?.delegate = nil
            central = nil
            seen.removeAll()
        }
    }

    /// Bluetooth was turned on or off: starts scanning, or reports the problem.
    /// - Parameter central: The Bluetooth manager or remote that reports.
    public func centralManagerDidUpdateState(_ central: CBCentralManager) {
        problem = BLE.problem(central.state)
        if central.state == .poweredOn {
            central.scanForPeripherals(withServices: [BLE.service], options: [CBCentralManagerScanOptionAllowDuplicatesKey: true])
        } else {
            seen.removeAll()
        }
        publish()
    }

    /// A scope camera was seen.
    /// - Parameters:
    ///   - central: The Bluetooth manager or remote that reports.
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - advertisementData: What it advertises, such as its name.
    ///   - RSSI: How strong its signal is, in dBm.
    public func centralManager(_ central: CBCentralManager, didDiscover peripheral: CBPeripheral,
                               advertisementData: [String: Any], rssi RSSI: NSNumber) {
        let name = advertisementData[CBAdvertisementDataLocalNameKey] as? String ?? peripheral.name ?? "Scope Camera"
        seen[peripheral.identifier] = (name, Date())
        publish()
    }

    /// Drops the scope cameras that were not seen lately.
    private func prune() {
        let cutoff = Date().addingTimeInterval(-Self.staleAfter)
        seen = seen.filter { $0.value.lastSeen > cutoff }
        publish()
    }

    /// Reports the list when it has changed.
    private func publish() {
        let hosts = seen.map { DiscoveredHost(name: $0.value.name, bluetoothID: $0.key) }.sorted { $0.name < $1.name }
        let snap = Snapshot(hosts: hosts, problem: problem)
        guard snap != lastSent else { return }
        lastSent = snap
        continuation.yield(snap)
    }
}

/// A remote's Bluetooth link to one scope camera. All callbacks run on `queue`.
final class BLEClientLink: NSObject, WireTransport, CBCentralManagerDelegate, CBPeripheralDelegate, @unchecked Sendable {
    let isLowBandwidth = true
    var onReady: (() -> Void)?
    var onMessage: ((WireMessage) -> Void)?
    var onClose: ((String?) -> Void)?

    /// Seconds to wait for a connection.
    static let connectTimeout: TimeInterval = 15

    private let peripheralID: UUID
    private let queue: DispatchQueue
    private var central: CBCentralManager?
    private var peripheral: CBPeripheral?
    private var toHost: CBCharacteristic?
    private var toRemote: CBCharacteristic?
    /// Set once the L2CAP channel is open; nil while connecting and on GATT.
    private var stream: L2CAPStream?
    private var reader = WireReader()
    private var outbox = Outbox()
    private var closed = false
    private var timeout: DispatchWorkItem?

    var linkKind: LinkKind { stream != nil ? .l2cap : .gatt }

    /// The remote's side of a link; it isn't connected yet.
    /// - Parameters:
    ///   - peripheralID: The scope camera, as found by the browser.
    ///   - queue: The queue everything runs on.
    init(peripheralID: UUID, queue: DispatchQueue) {
        self.peripheralID = peripheralID
        self.queue = queue
    }

    /// Connects, and gives up after `connectTimeout`.
    func start() {
        central = CBCentralManager(delegate: self, queue: queue)
        let t = DispatchWorkItem { [weak self] in self?.close("Could not connect over Bluetooth. Move closer to the scope camera.") }
        timeout = t
        queue.asyncAfter(deadline: .now() + Self.connectTimeout, execute: t)
    }

    /// Sends a message; does nothing once closed.
    /// - Parameters:
    ///   - data: The encoded message.
    ///   - completion: Called once the last packet is handed to the radio.
    func send(_ data: Data, completion: (@Sendable () -> Void)?) {
        guard !closed else { return }
        if let stream {
            stream.send(data, completion: completion)
            return
        }
        let max = peripheral?.maximumWriteValueLength(for: .withoutResponse) ?? 20
        outbox.append(BLEFraming.packets(for: data, maxLength: max), completion: completion)
        flush()
    }

    /// Hangs up and reports why.
    /// - Parameter reason: Why, for the user, or nil when there is nothing to tell.
    func close(_ reason: String?) {
        guard !closed else { return }
        closed = true
        timeout?.cancel()
        outbox.removeAll()
        if let stream, let central, let peripheral {
            stream.close()
            // Closing the channel tells the scope camera; then drop the radio link.
            queue.asyncAfter(deadline: .now() + 0.5) { withExtendedLifetime(self) { central.cancelPeripheralConnection(peripheral) } }
        } else if let central, let peripheral {
            // Say goodbye so the scope camera drops us even if iOS keeps the radio link up,
            // then disconnect once the write is acknowledged (or after a moment).
            if let toHost, peripheral.state == .connected {
                let max = peripheral.maximumWriteValueLength(for: .withResponse)
                peripheral.writeValue(BLEFraming.closePacket(nil, maxLength: max), for: toHost, type: .withResponse)
                // Keeps this link alive until then.
                queue.asyncAfter(deadline: .now() + 1) { withExtendedLifetime(self) { central.cancelPeripheralConnection(peripheral) } }
            } else {
                central.cancelPeripheralConnection(peripheral)
            }
        }
        let cb = onClose
        onReady = nil
        onMessage = nil
        onClose = nil
        cb?(reason)
    }

    /// Sends as many waiting packets as the radio takes.
    private func flush() {
        guard let peripheral, let toHost else { return }
        outbox.drain { packet in
            guard peripheral.canSendWriteWithoutResponse else { return false }
            peripheral.writeValue(packet, for: toHost, type: .withoutResponse)
            return true
        }
    }

    // MARK: CBCentralManagerDelegate

    /// Bluetooth was turned on or off: connects, or gives up.
    /// - Parameter central: The Bluetooth manager or remote that reports.
    func centralManagerDidUpdateState(_ central: CBCentralManager) {
        if let problem = BLE.problem(central.state) {
            close(problem)
            return
        }
        guard central.state == .poweredOn, peripheral == nil else { return }
        guard let p = central.retrievePeripherals(withIdentifiers: [peripheralID]).first else {
            close("The scope camera is no longer available over Bluetooth.")
            return
        }
        peripheral = p
        p.delegate = self
        central.connect(p)
    }

    /// Connected: looks for the app's service.
    /// - Parameters:
    ///   - central: The Bluetooth manager or remote that reports.
    ///   - peripheral: The Bluetooth manager or device that reports.
    func centralManager(_ central: CBCentralManager, didConnect peripheral: CBPeripheral) {
        peripheral.discoverServices([BLE.service])
    }

    /// The connection couldn't be made.
    /// - Parameters:
    ///   - central: The Bluetooth manager or remote that reports.
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - error: What went wrong, or nil.
    func centralManager(_ central: CBCentralManager, didFailToConnect peripheral: CBPeripheral, error: Error?) {
        close(error?.localizedDescription ?? "Could not connect over Bluetooth.")
    }

    /// The connection was lost.
    /// - Parameters:
    ///   - central: The Bluetooth manager or remote that reports.
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - error: What went wrong, or nil.
    func centralManager(_ central: CBCentralManager, didDisconnectPeripheral peripheral: CBPeripheral, error: Error?) {
        close(error?.localizedDescription ?? "The Bluetooth connection was lost.")
    }

    // MARK: CBPeripheralDelegate

    /// The scope camera's services are known: looks for the characteristics.
    /// - Parameters:
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - error: What went wrong, or nil.
    func peripheral(_ peripheral: CBPeripheral, didDiscoverServices error: Error?) {
        guard let service = peripheral.services?.first(where: { $0.uuid == BLE.service }) else {
            close(error?.localizedDescription ?? "The scope camera is not accepting Bluetooth remotes.")
            return
        }
        peripheral.discoverCharacteristics([BLE.toRemote, BLE.toHost, BLE.psm], for: service)
    }

    /// The characteristics are known: asks for the L2CAP channel, or uses GATT.
    /// - Parameters:
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - service: The service it is about.
    ///   - error: What went wrong, or nil.
    func peripheral(_ peripheral: CBPeripheral, didDiscoverCharacteristicsFor service: CBService, error: Error?) {
        let chars = service.characteristics ?? []
        guard let out = chars.first(where: { $0.uuid == BLE.toRemote }),
              let incoming = chars.first(where: { $0.uuid == BLE.toHost }) else {
            close(error?.localizedDescription ?? "The scope camera runs a different version of Collimation Buddy. Update both devices.")
            return
        }
        toHost = incoming
        toRemote = out
        if let psmChar = chars.first(where: { $0.uuid == BLE.psm }) {
            peripheral.readValue(for: psmChar) // then open the L2CAP channel
        } else {
            useGATT()
        }
    }

    /// Fallback when the L2CAP channel is unavailable.
    private func useGATT() {
        guard !closed, let peripheral, let toRemote else { return }
        peripheral.setNotifyValue(true, for: toRemote)
    }

    /// Reports that the link is ready.
    private func ready() {
        guard !closed else { return }
        timeout?.cancel()
        onReady?()
    }

    /// The L2CAP channel was opened; falls back to GATT when it wasn't.
    /// - Parameters:
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - channel: The opened channel, or nil when it failed.
    ///   - error: What went wrong, or nil.
    func peripheral(_ peripheral: CBPeripheral, didOpen channel: CBL2CAPChannel?, error: Error?) {
        guard !closed else { return }
        guard let channel, error == nil, let input = channel.inputStream, let output = channel.outputStream else {
            useGATT()
            return
        }
        let s = L2CAPStream(input: input, output: output, owner: channel, queue: queue)
        s.onBytes = { [weak self] bytes in self?.receive(bytes) }
        s.onClosed = { [weak self] reason in self?.close(reason ?? "The scope camera closed the connection.") }
        stream = s
        ready()
    }

    /// The scope camera will send packets from now on, or can't.
    /// - Parameters:
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - characteristic: The characteristic it is about.
    ///   - error: What went wrong, or nil.
    func peripheral(_ peripheral: CBPeripheral, didUpdateNotificationStateFor characteristic: CBCharacteristic, error: Error?) {
        guard characteristic.uuid == BLE.toRemote else { return }
        if let error {
            close(error.localizedDescription)
        } else if characteristic.isNotifying {
            ready()
        }
    }

    /// Handles bytes from the scope camera. A message that can't be read ends the link.
    /// - Parameter bytes: The next bytes of the stream.
    private func receive(_ bytes: Data) {
        guard !closed else { return }
        do {
            for m in try reader.append(bytes) {
                onMessage?(m)
                if closed { return }
            }
        } catch {
            close("Received malformed data")
        }
    }

    /// A packet, or the channel number, arrived.
    /// - Parameters:
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - characteristic: The characteristic it is about.
    ///   - error: What went wrong, or nil.
    func peripheral(_ peripheral: CBPeripheral, didUpdateValueFor characteristic: CBCharacteristic, error: Error?) {
        guard !closed else { return }
        if characteristic.uuid == BLE.psm {
            if error == nil, stream == nil, let psm = BLE.decodePSM(characteristic.value) {
                peripheral.openL2CAPChannel(psm)
            } else {
                useGATT()
            }
            return
        }
        guard characteristic.uuid == BLE.toRemote, let value = characteristic.value else { return }
        switch BLEFraming.parse(value) {
        case .data(let bytes):
            receive(bytes)
        case .close(let reason):
            close(reason ?? "The scope camera closed the connection.")
        case nil:
            break
        }
    }

    /// The radio can take packets again: sends what is waiting.
    /// - Parameter peripheral: The Bluetooth manager or device that reports.
    func peripheralIsReady(toSendWriteWithoutResponse peripheral: CBPeripheral) {
        flush()
    }

    /// The scope camera changed its services: the link ends when the app's one is gone.
    /// - Parameters:
    ///   - peripheral: The Bluetooth manager or device that reports.
    ///   - invalidatedServices: The services that are gone.
    func peripheral(_ peripheral: CBPeripheral, didModifyServices invalidatedServices: [CBService]) {
        if invalidatedServices.contains(where: { $0.uuid == BLE.service }) {
            close("The scope camera stopped accepting Bluetooth remotes.")
        }
    }
}
