import Foundation
import Testing
@testable import CollimationCore
@testable import RemoteLink

struct WireTests {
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

    @Test func rejectsOversizedLength() {
        var reader = WireReader()
        var bad = Data()
        bad.append(bigEndian: UInt32(WireCodec.maxMessageSize + 1))
        #expect(throws: WireError.self) { _ = try reader.append(bad) }
    }
}

struct MessageCodingTests {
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

    @Test func hostMessagesRoundTrip() throws {
        for m in [HostMessage.hello(HelloInfo(deviceName: "iPhone")), .state(Self.state)] {
            #expect(try JSONDecoder().decode(HostMessage.self, from: JSONEncoder().encode(m)) == m)
        }
    }

    @Test func commandsRoundTrip() throws {
        let commands: [RemoteCommand] = [
            .hello(HelloInfo(deviceName: "iPad")), .setAnalysisMode(.fine), .setObservingMode(.night),
            .setCameraSettings(.default), .setAutoExposure(false), .setUsesSimulatedStar(true),
            .startScrewCalibration, .confirmScrewTurned, .cancelScrewCalibration, .clearScrewCalibration,
            .setSoundCues(false), .simulateScrewTurn(ScrewInstruction(screw: .a, turns: 0.125)),
        ]
        for c in commands {
            #expect(try JSONDecoder().decode(RemoteCommand.self, from: JSONEncoder().encode(c)) == c)
        }
    }
}

struct ImageCodecTests {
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
    @Test func stateFramesAndCommandsFlowBothWays() async throws {
        let host = RemoteHost(deviceName: "Test Scope", advertise: false)
        var hostEvents = host.events.makeAsyncIterator()
        host.publish(state: MessageCodingTests.state) // published before anyone connects
        host.start()
        guard case .ready(let port)? = await hostEvents.next() else {
            Issue.record("host did not start")
            return
        }

        let client = RemoteClient(host: .local(port: port), deviceName: "Test Remote")
        var clientEvents = client.events.makeAsyncIterator()
        client.start()

        guard case .connected(let hello)? = await clientEvents.next() else {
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
