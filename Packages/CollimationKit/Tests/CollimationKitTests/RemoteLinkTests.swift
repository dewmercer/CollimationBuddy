// Packages/CollimationKit/Tests/CollimationKitTests/RemoteLinkTests.swift
//
// Purpose:
//   Tests for the remote link: messages, pairing, Bluetooth packets, and whole connections over the
//   network and over streams.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Synchronization
import Testing
@testable import CollimationCore
@testable import RemoteLink

struct WireTests {
    /// Messages are put together wherever the stream is cut.
    @Test func reassemblesMessagesSplitAtEveryBoundary() throws {
        let messages: [WireMessage] = [
            .json(Data("{\"a\":1}".utf8)),
            .frame(header: Data("{\"id\":7}".utf8), image: Data((0..<300).map { UInt8($0 % 256) })),
            .json(Data("[]".utf8)),
        ]
        let stream = messages.reduce(Data()) { $0 + WireCodec.encode($1) }
        for chunk in [1, 2, 3, 7, 64, stream.count] {
            var reader = WireReader()
            var got: [WireMessage] = []
            var i = 0
            while i < stream.count {
                let end = min(i + chunk, stream.count)
                got += try reader.append(stream.subdata(in: i..<end))
                i = end
            }
            #expect(got == messages, "chunk size \(chunk)")
        }
    }

    /// A message that claims to be too long is refused.
    @Test func rejectsOversizedLength() {
        var reader = WireReader()
        var bad = Data()
        bad.append(bigEndian: UInt32(WireCodec.maxMessageSize + 1))
        #expect(throws: WireError.self) { _ = try reader.append(bad) }
    }
}

struct MessageCodingTests {
    /// A session state for the tests.
    static let state = SessionState(
        analysisMode: .coarse, observingMode: .day, cameraSettings: .default,
        cameraCapabilities: CameraCapabilities(lenses: [.wide], exposureRange: 0.001...1, isoRange: 50...3200,
                                               zoomRange: 1...5, supportsFocusLock: true),
        autoExposure: true, usesSimulatedStar: false, framesPerSecond: 12, statusMessage: nil,
        estimate: .init(mode: .coarse, vector: Point2(1, 2), error: 0.02, radius: 80, confidence: 0.7, sampleCount: 9),
        guidance: GuidanceState(isCalibrated: true, calibrationPhase: .awaitingTurn(.b),
                                instructions: [ScrewInstruction(screw: .c, turns: -0.25)]),
        soundCues: true, isCapturing: true, remoteViewers: 1
    )

    /// The star guide's state survives being sent.
    @Test func starGuideStateRoundTrips() throws {
        var s = Self.state
        s.starGuide.location = GeoLocation(latitude: 51.5, longitude: -0.1)
        s.starGuide.suggestions = [StarSuggestion(name: "Vega", constellation: "Lyra", magnitude: 0,
                                                  position: Horizontal(azimuth: 290, altitude: 60), note: "n")]
        s.starGuide.syncedStars = ["Capella"]
        s.mount.activity = .slewing("Vega")
        #expect(try JSONDecoder().decode(SessionState.self, from: JSONEncoder().encode(s)) == s)
    }

    /// The seeing survives being sent, and may be left out.
    @Test func seeingRoundTripsAndIsOptional() throws {
        var s = Self.state
        s.seeing = SeeingReading(mode: .coarse, rating: .fair, scatter: 0.012, ratio: 0.8)
        #expect(try JSONDecoder().decode(SessionState.self, from: JSONEncoder().encode(s)) == s)
        // State from a scope camera that doesn't send seeing still decodes.
        var json = try #require(JSONSerialization.jsonObject(with: JSONEncoder().encode(s)) as? [String: Any])
        json["seeing"] = nil
        let decoded = try JSONDecoder().decode(SessionState.self, from: JSONSerialization.data(withJSONObject: json))
        #expect(decoded.seeing == nil)
    }

    /// Profiles and their commands survive being sent.
    @Test func profileStateAndCommandsRoundTrip() throws {
        var s = Self.state
        let a = UUID(), b = UUID()
        s.profiles = [ProfileSummary(id: a, name: "My Telescope"), ProfileSummary(id: b, name: "Edge HD")]
        s.activeProfileID = b
        #expect(try JSONDecoder().decode(SessionState.self, from: JSONEncoder().encode(s)) == s)
        for c: RemoteCommand in [.selectProfile(a), .createProfile("C11"), .deleteProfile(b)] {
            #expect(try JSONDecoder().decode(RemoteCommand.self, from: JSONEncoder().encode(c)) == c)
        }
    }

    /// The history's messages survive being sent.
    @Test func historyMessagesRoundTrip() throws {
        let entry = SessionLogEntry(profileID: UUID(), started: Date(timeIntervalSince1970: 1000),
                                    before: LoggedReading(mode: .coarse, error: 0.095, seeing: .fair),
                                    after: LoggedReading(mode: .fine, error: 0.01, seeing: nil),
                                    collimatedAt: Date(timeIntervalSince1970: 1600), hasBeforePicture: true)
        for c: RemoteCommand in [.requestHistory(profileID: entry.profileID),
                                 .requestHistoryPicture(entryID: entry.id, after: true), .deleteHistoryEntry(entry.id)] {
            #expect(try JSONDecoder().decode(RemoteCommand.self, from: JSONEncoder().encode(c)) == c)
        }
        for m: HostMessage in [.history(profileID: entry.profileID, entries: [entry]),
                               .historyPicture(entryID: entry.id, after: false, jpeg: Data([1, 2])),
                               .historyPicture(entryID: entry.id, after: true, jpeg: nil)] {
            #expect(try JSONDecoder().decode(HostMessage.self, from: JSONEncoder().encode(m)) == m)
        }
        var s = Self.state
        s.historyRevision = 3
        #expect(try JSONDecoder().decode(SessionState.self, from: JSONEncoder().encode(s)) == s)
        #expect(RemoteLink.protocolVersion == 9)
    }

    /// The backlash setting survives being sent, and a scope camera without it can still be read.
    @Test func backlashSettingRoundTrips() throws {
        let command = RemoteCommand.setCompensatesBacklash(true)
        #expect(try JSONDecoder().decode(RemoteCommand.self, from: JSONEncoder().encode(command)) == command)
        var s = Self.state
        #expect(!String(decoding: try JSONEncoder().encode(s), as: UTF8.self).contains("compensatesBacklash"))
        s.compensatesBacklash = true
        #expect(try JSONDecoder().decode(SessionState.self, from: JSONEncoder().encode(s)) == s)
    }

    /// The scope camera's messages survive being sent.
    @Test func hostMessagesRoundTrip() throws {
        let messages: [HostMessage] = [
            .hello(HelloInfo(deviceName: "iPhone", deviceID: "H", nonce: Data([1, 2, 3]))),
            .pinRequired(attemptsLeft: 2), .welcome(token: Data([9, 9])), .welcome(token: nil), .state(Self.state),
        ]
        for m in messages {
            #expect(try JSONDecoder().decode(HostMessage.self, from: JSONEncoder().encode(m)) == m)
        }
    }

    /// All commands survive being sent.
    @Test func commandsRoundTrip() throws {
        let commands: [RemoteCommand] = [
            .hello(HelloInfo(deviceName: "iPad", deviceID: "R", proof: Data([4]))), .pairingPIN(proof: Data([5, 6])),
            .setAnalysisMode(.fine), .setObservingMode(.night),
            .setCameraSettings(.default), .setAutoExposure(false), .setUsesSimulatedStar(true),
            .startScrewCalibration, .confirmScrewTurned, .cancelScrewCalibration, .clearScrewCalibration,
            .keepScrewCalibration, .setScrewPlacement(ScrewPlacement(angle: 1.25, isMirrored: true)), .setScrewPlacement(nil),
            .setSoundCues(false), .simulateScrewTurn(ScrewInstruction(screw: .a, turns: 0.125)),
            .setStarAltitudes(min: 25, max: 65), .syncOnStar("Vega"), .slewToStar("Deneb"), .clearStarSyncs, .updateLocation,
        ]
        for c in commands {
            #expect(try JSONDecoder().decode(RemoteCommand.self, from: JSONEncoder().encode(c)) == c)
        }
    }
}

struct ImageCodecTests {
    /// A frame sent as JPEG can still be measured.
    @Test func jpegFrameStaysMeasurable() throws {
        var s = StarRenderer.Defocused()
        s.width = 960; s.height = 540
        s.center = Point2(480, 270)
        s.shadowOffset = Point2(5, -2)
        let image = StarRenderer.render(s)
        let jpeg = try #require(ImageCodec.encodeJPEG(image))
        #expect(jpeg.count < 120_000, "JPEG is \(jpeg.count) bytes")
        let decoded = try #require(ImageCodec.decodeJPEG(jpeg))
        #expect(decoded.width == 960 && decoded.height == 540)
        let c = try #require(RingAnalyzer.analyze(decoded).coarse)
        #expect((c.offset - s.shadowOffset).length < 0.5)
    }
}

/// A real host and client over loopback TCP (no Bonjour).
struct LoopbackTests {
    /// State, frames and commands flow both ways.
    @Test func stateFramesAndCommandsFlowBothWays() async throws {
        let host = RemoteHost.patient(deviceName: "Test Scope", pairing: .inMemory())
        var hostEvents = host.events.makeAsyncIterator()
        host.publish(state: MessageCodingTests.state) // published before anyone connects
        host.start()
        guard case .ready(let port)? = await hostEvents.next() else {
            Issue.record("host did not start")
            return
        }

        let client = RemoteClient(host: .local(port: port), deviceName: "Test Remote", pairing: .inMemory())
        var clientEvents = client.events.makeAsyncIterator()
        client.start()

        // First connection: the host shows a PIN, the remote must enter it.
        guard case .pairingRequested(let request)? = await hostEvents.next() else {
            Issue.record("host should ask to pair")
            return
        }
        #expect(request.deviceName == "Test Remote")
        guard case .pinRequired(Pairing.maxPINAttempts)? = await clientEvents.next() else {
            Issue.record("client should be asked for the PIN")
            return
        }
        client.send(.setObservingMode(.day)) // ignored: not paired yet
        client.submitPIN(request.pin)
        guard case .pairingEnded(request.id)? = await hostEvents.next() else {
            Issue.record("host should hide the PIN")
            return
        }

        guard case .connected(let hello, .network)? = await clientEvents.next() else {
            Issue.record("client did not connect")
            return
        }
        #expect(hello.deviceName == "Test Scope")
        guard case .state(let s)? = await clientEvents.next() else {
            Issue.record("late joiner should receive the last state")
            return
        }
        #expect(s == MessageCodingTests.state)
        guard case .viewersChanged(1)? = await hostEvents.next() else {
            Issue.record("host should count the viewer")
            return
        }

        // Frame host → client.
        let image = StarRenderer.render(StarRenderer.Defocused())
        host.publish(frame: image, result: RingAnalyzer.analyze(image))
        guard case .frame(let received, let header)? = await clientEvents.next() else {
            Issue.record("no frame")
            return
        }
        #expect(received.width == image.width && received.height == image.height)
        #expect(header.result?.coarse != nil)

        // Command client → host.
        client.send(.setObservingMode(.night))
        guard case .command(.setObservingMode(.night))? = await hostEvents.next() else {
            Issue.record("host did not receive the command")
            return
        }

        client.cancel()
        guard case .viewersChanged(0)? = await hostEvents.next() else {
            Issue.record("host should notice the disconnect")
            return
        }
        host.stop()
    }
}

/// PIN pairing over loopback TCP.
struct PairingTests {
    /// Starts a scope camera on this computer.
    /// - Parameter store: Its tokens.
    /// - Returns: The host, its events and its port, or nil when it couldn't start.
    static func startHost(_ store: PairingStore) async -> (RemoteHost, AsyncStream<RemoteHost.Event>.Iterator, UInt16)? {
        let host = RemoteHost.patient(deviceName: "Scope", pairing: store)
        var events = host.events.makeAsyncIterator()
        host.start()
        guard case .ready(let port)? = await events.next() else { return nil }
        return (host, events, port)
    }

    /// A paired remote reconnects without a PIN.
    @Test func pairedRemoteReconnectsWithoutPIN() async throws {
        let hostStore = PairingStore.inMemory(), remoteStore = PairingStore.inMemory()
        guard var (host, hostEvents, port) = await Self.startHost(hostStore) else {
            Issue.record("host did not start")
            return
        }

        let first = RemoteClient(host: .local(port: port), deviceName: "iPad", pairing: remoteStore)
        var firstEvents = first.events.makeAsyncIterator()
        first.start()
        guard case .pairingRequested(let request)? = await hostEvents.next(),
              case .pinRequired? = await firstEvents.next() else {
            Issue.record("expected a pairing request")
            return
        }
        first.submitPIN("\(request.pin.prefix(3))-\(request.pin.dropFirst(3))") // separators are ignored
        guard case .connected? = await firstEvents.next() else {
            Issue.record("pairing failed")
            return
        }
        #expect(hostStore.pairedCount == 1)
        first.cancel()

        // A new host instance with the same store (the app relaunched): no PIN this time.
        host.stop()
        guard let restarted = await Self.startHost(hostStore) else {
            Issue.record("host did not restart")
            return
        }
        (host, hostEvents, port) = restarted
        let second = RemoteClient(host: .local(port: port), deviceName: "iPad", pairing: remoteStore)
        var secondEvents = second.events.makeAsyncIterator()
        second.start()
        guard case .connected? = await secondEvents.next() else {
            Issue.record("a paired remote should connect straight away")
            return
        }
        guard case .viewersChanged(1)? = await hostEvents.next() else {
            Issue.record("host should admit the paired remote without a PIN")
            return
        }

        // Forgetting disconnects the remote, and the PIN is needed again.
        host.forgetPairedRemotes()
        guard case .disconnected? = await secondEvents.next() else {
            Issue.record("forgetting should disconnect the remote")
            return
        }
        #expect(hostStore.pairedCount == 0)
        let third = RemoteClient(host: .local(port: port), deviceName: "iPad", pairing: remoteStore)
        var thirdEvents = third.events.makeAsyncIterator()
        third.start()
        guard case .pinRequired? = await thirdEvents.next() else {
            Issue.record("a forgotten remote should be asked for a PIN")
            return
        }
        third.cancel()
        host.stop()
    }

    /// Too many wrong PINs end the connection.
    @Test func wrongPINsHangUp() async throws {
        let hostStore = PairingStore.inMemory()
        guard let (host, hostEvents0, port) = await Self.startHost(hostStore) else {
            Issue.record("host did not start")
            return
        }
        var hostEvents = hostEvents0
        let client = RemoteClient(host: .local(port: port), deviceName: "Mac", pairing: .inMemory())
        var events = client.events.makeAsyncIterator()
        client.start()
        guard case .pairingRequested(let request)? = await hostEvents.next() else {
            Issue.record("expected a pairing request")
            return
        }
        let wrong = request.pin == "000000" ? "111111" : "000000"
        var attempts: [Int] = []
        var last: RemoteClient.Event?
        while let e = await events.next() {
            guard case .pinRequired(let left) = e else { last = e; break }
            attempts.append(left)
            client.submitPIN(wrong)
        }
        #expect(attempts == [3, 2, 1])
        guard case .disconnected(RemoteClient.wrongPINReason)? = last else {
            Issue.record("expected a wrong-PIN disconnect, got \(String(describing: last))")
            return
        }
        guard case .pairingEnded(request.id)? = await hostEvents.next() else {
            Issue.record("host should hide the PIN")
            return
        }
        #expect(hostStore.pairedCount == 0)
        host.stop()
    }

    /// A proof depends on the secret and on the random bytes.
    @Test func proofsDependOnSecretAndNonce() {
        let n1 = Pairing.randomBytes(32), n2 = Pairing.randomBytes(32)
        let p = Pairing.proof(secret: Data("123456".utf8), nonce: n1)
        #expect(Pairing.verify(p, secret: Data("123456".utf8), nonce: n1))
        #expect(!Pairing.verify(p, secret: Data("123457".utf8), nonce: n1))
        #expect(!Pairing.verify(p, secret: Data("123456".utf8), nonce: n2))
        #expect(Pairing.newPIN().count == Pairing.pinLength)
        #expect(Pairing.normalizedPIN(" 12-34 56") == "123456")
    }
}

struct BluetoothFramingTests {
    /// Bluetooth packets are put together into the messages they came from.
    @Test func packetsReassembleIntoTheOriginalMessages() throws {
        let messages: [WireMessage] = [
            .json(Data("{\"hello\":true}".utf8)),
            .frame(header: Data("{\"id\":1}".utf8), image: Data((0..<5000).map { UInt8($0 % 251) })),
        ]
        let stream = messages.reduce(Data()) { $0 + WireCodec.encode($1) }
        for maxLength in [2, 20, 182, 512] {
            let packets = BLEFraming.packets(for: stream, maxLength: maxLength)
            #expect(packets.allSatisfy { $0.count <= maxLength })
            var reader = WireReader()
            var got: [WireMessage] = []
            for p in packets {
                guard case .data(let bytes)? = BLEFraming.parse(p) else {
                    Issue.record("not a data packet")
                    return
                }
                got += try reader.append(bytes)
            }
            #expect(got == messages, "max length \(maxLength)")
        }
    }

    /// The closing packet carries its reason.
    @Test func closePacketCarriesTheReason() {
        #expect(BLEFraming.parse(BLEFraming.closePacket("Wrong PIN", maxLength: 182)) == .close("Wrong PIN"))
        #expect(BLEFraming.parse(BLEFraming.closePacket(nil, maxLength: 182)) == .close(nil))
        #expect(BLEFraming.closePacket(String(repeating: "x", count: 100), maxLength: 20).count == 20)
        #expect(BLEFraming.parse(Data()) == nil)
        #expect(BLEFraming.parse(Data([7, 1])) == nil)
    }

    /// Problems that retrying can't fix are recognized.
    @Test func permanentProblemsAreRecognized() {
        #expect(BluetoothBrowser.isPermanentProblem("Bluetooth is off."))
        #expect(!BluetoothBrowser.isPermanentProblem("The Bluetooth connection was lost."))
        #expect(!BluetoothBrowser.isPermanentProblem(nil))
    }
}

struct LowBandwidthFrameTests {
    /// A frame sent smaller is scaled back and can still be measured.
    @Test func smallFrameScalesBackAndStaysMeasurable() throws {
        var s = StarRenderer.Defocused()
        s.width = 1920; s.height = 1080
        s.center = Point2(960, 540)
        s.shadowOffset = Point2(8, -3)
        let image = StarRenderer.render(s)
        let full = try #require(ImageCodec.encodeJPEG(image))
        let small = try #require(ImageCodec.encodeJPEG(image, quality: ImageCodec.lowBandwidthQuality,
                                                         maxDimension: ImageCodec.lowBandwidthMaxDimension))
        #expect(small.count * 3 < full.count, "small \(small.count) vs full \(full.count) bytes")
        let shrunk = try #require(ImageCodec.decodeJPEG(small))
        #expect(max(shrunk.width, shrunk.height) == ImageCodec.lowBandwidthMaxDimension)
        // Restored to the camera's size, the star lands where the overlay expects it.
        let restored = try #require(ImageCodec.decodeJPEG(small, width: 1920, height: 1080))
        #expect(restored.width == 1920 && restored.height == 1080)
        let r = RingAnalyzer.analyze(restored)
        let center = try #require(r.starCenter)
        #expect((center - s.center).length < 6, "center off by \((center - s.center).length) px")
    }

    /// Frames with absurd sizes are refused.
    @Test func rejectsAbsurdFrameSizes() {
        let jpeg = ImageCodec.encodeJPEG(LumaImage(width: 8, height: 8, pixels: [UInt8](repeating: 0, count: 64)))!
        #expect(ImageCodec.decodeJPEG(jpeg, width: 100_000, height: 100_000) == nil)
        #expect(ImageCodec.decodeJPEG(jpeg, width: 0, height: 10) == nil)
        // Sizes whose product overflows Int must be refused, not trap.
        #expect(ImageCodec.decodeJPEG(jpeg, width: Int.max / 2, height: 4) == nil)
    }
}

/// L2CAP links over in-memory stream pairs (the same code path as a Bluetooth channel).
struct L2CAPLinkTests {
    /// Two connected stream ends, like the two sides of an L2CAP channel.
    /// - Parameter bufferSize: How many bytes fit in the streams. Valid range: above 0.
    /// - Returns: The streams of both ends.
    static func pipe(bufferSize: Int = 4096) -> ((InputStream, OutputStream), (InputStream, OutputStream)) {
        var aIn: InputStream?, bOut: OutputStream?, bIn: InputStream?, aOut: OutputStream?
        Stream.getBoundStreams(withBufferSize: bufferSize, inputStream: &aIn, outputStream: &bOut)
        Stream.getBoundStreams(withBufferSize: bufferSize, inputStream: &bIn, outputStream: &aOut)
        return ((aIn!, aOut!), (bIn!, bOut!))
    }

    final class Box: @unchecked Sendable { var streams: (InputStream, OutputStream) ; init(_ s: (InputStream, OutputStream)) { streams = s } }

    /// Messages flow both ways, and each end notices when the other closes.
    @Test func messagesFlowBothWaysAndCloseIsNoticed() async throws {
        let (a, b) = Self.pipe()
        let qa = DispatchQueue(label: "a"), qb = DispatchQueue(label: "b")
        let linkA = L2CAPLink(stream: L2CAPStream(input: a.0, output: a.1, owner: nil, queue: qa), queue: qa)
        let linkB = L2CAPLink(stream: L2CAPStream(input: b.0, output: b.1, owner: nil, queue: qb), queue: qb)
        let (events, cont) = AsyncStream.makeStream(of: String.self)
        qb.sync {
            linkB.onMessage = { m in
                if case .frame(_, let image) = m { cont.yield("frame \(image.count)") }
                if case .json(let d) = m { cont.yield(String(decoding: d, as: UTF8.self)) }
            }
            linkB.onClose = { _ in cont.yield("closed") }
        }
        qa.sync {
            linkA.onMessage = { m in if case .json(let d) = m { cont.yield("A got " + String(decoding: d, as: UTF8.self)) } }
            linkA.start(); linkB.start()
            // Larger than the stream buffer, so it goes out in many writes.
            let big = Data((0..<200_000).map { UInt8($0 % 253) })
            linkA.send(WireCodec.encode(.json(Data("hello".utf8))), completion: nil)
            linkA.send(WireCodec.encode(.frame(header: Data("{}".utf8), image: big))) { cont.yield("sent") }
        }
        qb.sync { linkB.send(WireCodec.encode(.json(Data("reply".utf8))), completion: nil) }

        var got: [String] = []
        for await e in events {
            got.append(e)
            if got.count == 4 { break }
        }
        #expect(Set(got) == ["hello", "frame 200000", "sent", "A got reply"])
        #expect(got.firstIndex(of: "hello")! < got.firstIndex(of: "frame 200000")!)

        qa.sync { linkA.close(nil) }
        for await e in events where e == "closed" { break }
    }

    /// Pairing and small frames work over an L2CAP channel's streams.
    @Test func pairingAndSmallFramesOverL2CAP() async throws {
        let (a, b) = Self.pipe(bufferSize: 2048)
        let hostSide = Box(a)
        let host = RemoteHost.patient(deviceName: "Scope", pairing: .inMemory())
        var hostEvents = host.events.makeAsyncIterator()
        let client = RemoteClient(deviceName: "iPad", pairing: .inMemory()) { q in
            L2CAPLink(stream: L2CAPStream(input: b.0, output: b.1, owner: nil, queue: q), queue: q)
        }
        var events = client.events.makeAsyncIterator()
        client.start()
        // Only now: the scope camera speaks first, and the streams deliver it even to a remote that has not started.
        host.attach { q in
            L2CAPLink(stream: L2CAPStream(input: hostSide.streams.0, output: hostSide.streams.1, owner: nil, queue: q), queue: q)
        }

        guard case .pairingRequested(let request)? = await hostEvents.next(),
              case .pinRequired? = await events.next() else {
            Issue.record("expected a PIN request")
            return
        }
        client.submitPIN(request.pin)
        guard case .connected(_, .l2cap)? = await events.next() else {
            Issue.record("pairing over L2CAP failed")
            return
        }

        var s = StarRenderer.Defocused()
        s.width = 1920; s.height = 1080
        s.center = Point2(900, 500)
        let image = StarRenderer.render(s)
        host.publish(frame: image, result: RingAnalyzer.analyze(image))
        guard case .frame(let received, let header)? = await events.next() else {
            Issue.record("no frame")
            return
        }
        // Sent small, restored to the camera's size.
        #expect(received.width == 1920 && received.height == 1080)
        #expect(header.width == 1920)

        // A burst of states is coalesced: far fewer arrive than were published.
        for k in 0..<50 {
            var st = MessageCodingTests.state
            st.framesPerSecond = Double(k)
            host.publish(state: st)
        }
        var lastFPS = -1.0, count = 0
        while lastFPS != 49, let e = await events.next() {
            if case .state(let st) = e { lastFPS = st.framesPerSecond; count += 1 }
        }
        #expect(count < 10, "\(count) states arrived")
        client.cancel()
        host.stop()
    }
}

/// A link that can be made to look as slow as a bad WiFi connection: it takes data, but does not
/// say it is ready for more until `release`.
final class StallingLink: WireTransport, @unchecked Sendable {
    private let link: TappedLink
    // The owner's queue only, except `sent`.
    private var isStalled = false
    private var waiting: [@Sendable () -> Void] = []
    /// Messages sent since `stall`.
    let sent = Mutex(0)

    /// A link that counts what is sent and can hold it back.
    /// - Parameter link: The link.
    init(_ link: TappedLink) { self.link = link }

    var isLowBandwidth: Bool { link.isLowBandwidth }
    var linkKind: LinkKind { link.linkKind }
    var onReady: (() -> Void)? { get { link.onReady } set { link.onReady = newValue } }
    var onMessage: ((WireMessage) -> Void)? { get { link.onMessage } set { link.onMessage = newValue } }
    var onClose: ((String?) -> Void)? { get { link.onClose } set { link.onClose = newValue } }
    /// Starts the link.
    func start() { link.start() }
    /// Closes the link.
    /// - Parameter reason: Why, or nil.
    func close(_ reason: String?) { link.close(reason) }
    /// Counts a message and sends it, keeping its completion until the test lets it go.
    /// - Parameters:
    ///   - data: The message.
    ///   - completion: Called once the test lets it go.
    func send(_ data: Data, completion: (@Sendable () -> Void)?) {
        sent.withLock { $0 += 1 }
        link.send(data) { [self] in
            if isStalled { waiting.append { completion?() } } else { completion?() }
        }
    }
    /// Call on the owner's queue.
    func stall() {
        isStalled = true
        sent.withLock { $0 = 0 }
    }
    /// Call on the owner's queue.
    func release() {
        isStalled = false
        let all = waiting
        waiting = []
        all.forEach { $0() }
    }
}

struct SlowRemoteTests {
    /// States used to pile up in memory for a remote on a slow network, which then ran further and further behind.
    @Test func aSlowRemoteGetsOnlyTheNewestState() async throws {
        let pair = TappedLink.Pair()
        let host = RemoteHost.patient(deviceName: "Scope")
        var hostEvents = host.events.makeAsyncIterator()
        let client = RemoteClient(deviceName: "iPad", pairing: .inMemory()) { pair.make($0) }
        var events = client.events.makeAsyncIterator()
        client.start()
        let made = Mutex<(StallingLink, DispatchQueue)?>(nil)
        host.attach { queue in
            let link = StallingLink(pair.make(queue))
            made.withLock { $0 = (link, queue) }
            return link
        }
        guard case .pairingRequested(let request)? = await hostEvents.next(), case .pinRequired? = await events.next() else {
            Issue.record("expected a pairing request")
            return
        }
        client.submitPIN(request.pin)
        guard case .connected? = await events.next() else {
            Issue.record("pairing failed")
            return
        }
        let (link, queue) = try #require(made.withLock { $0 })
        queue.sync { link.stall() }
        for n in 1...50 {
            var state = MessageCodingTests.state
            state.statusMessage = "\(n)"
            host.publish(state: state)
        }
        queue.sync {} // all fifty have been handled
        #expect(link.sent.withLock { $0 } == 1, "the others wait for the first to be taken")
        queue.sync { link.release() }
        var seen: [String?] = []
        while seen.last != "50", let event = await events.next() {
            if case .state(let s) = event { seen.append(s.statusMessage) }
        }
        #expect(seen == ["1", "50"])
        client.cancel()
        host.stop()
    }
}
