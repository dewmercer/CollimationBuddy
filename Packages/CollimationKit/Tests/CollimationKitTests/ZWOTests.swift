// Packages/CollimationKit/Tests/CollimationKitTests/ZWOTests.swift
//
// Purpose:
//   Tests for astronomy cameras: gain, sensor regions, frame conversion, and capturing with an
//   imitation driver.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
import Synchronization
@testable import CollimationCore

struct ZWOGainTests {
    /// Some USB cameras report a gain of up to 65535; an infinite value can't be sent to remotes.
    @Test func veryHighGainsStayFinite() throws {
        for gain in [61_000, 65_535, Int.max] {
            let iso = ZWOGain.isoEquivalent(gain: gain)
            #expect(iso.isFinite)
            _ = try JSONEncoder().encode([iso])
        }
        #expect(ZWOGain.gain(isoEquivalent: ZWOGain.isoEquivalent(gain: 50_000)) == 50_000)
    }

    /// Gains give the right ISO-equivalents.
    @Test func isoEquivalentValues() {
        #expect(ZWOGain.isoEquivalent(gain: 0) == 100)
        #expect(abs(ZWOGain.isoEquivalent(gain: 200) - 1000) < 1e-9)
    }

    /// An ISO of 0 or less gives gain 0.
    @Test func gainIsSafeForNonPositiveISO() {
        #expect(ZWOGain.gain(isoEquivalent: 0) == 0)
        #expect(ZWOGain.gain(isoEquivalent: -50) == 0)
        #expect(ZWOGain.gain(isoEquivalent: .nan) == 0)
        #expect(ZWOGain.gain(isoEquivalent: .infinity) == 0)
    }

    /// A gain survives the way to ISO and back.
    @Test func gainRoundTrips() {
        for g in [0, 60, 255, 600] {
            #expect(ZWOGain.gain(isoEquivalent: ZWOGain.isoEquivalent(gain: g)) == g)
        }
    }

    /// Capabilities with a kind of sensitivity.
    /// - Parameter s: The kind.
    /// - Returns: The capabilities.
    private func caps(_ s: Sensitivity) -> CameraCapabilities {
        CameraCapabilities(lenses: [.wide], exposureRange: 0.001...1, isoRange: 100...1000,
                           zoomRange: 1...1, supportsFocusLock: false, sensitivity: s)
    }

    /// Capabilities from an earlier version, without the kind of sensitivity, can be read.
    @Test func capabilitiesDecodeWithoutSensitivity() throws {
        let data = try JSONEncoder().encode(caps(.gain))
        var obj = try #require(JSONSerialization.jsonObject(with: data) as? [String: Any])
        #expect(obj["sensitivity"] != nil)
        obj.removeValue(forKey: "sensitivity")
        let stripped = try JSONSerialization.data(withJSONObject: obj)
        let decoded = try JSONDecoder().decode(CameraCapabilities.self, from: stripped)
        #expect(decoded.sensitivity == .iso)
    }

    /// The kind of sensitivity survives being sent.
    @Test func sensitivityRoundTrips() throws {
        let data = try JSONEncoder().encode(caps(.gain))
        let decoded = try JSONDecoder().decode(CameraCapabilities.self, from: data)
        #expect(decoded.sensitivity == .gain)
        #expect(decoded == caps(.gain))
    }
}

struct ZWOFrameTests {
    /// 1× zoom reads the whole sensor.
    @Test func fullFrameRegion() {
        #expect(ZWORegion.centered(sensorWidth: 3840, sensorHeight: 2160, zoom: 1)
                == ZWORegion(x: 0, y: 0, width: 3840, height: 2160, downscale: 4))
    }

    /// 2× zoom reads the middle half.
    @Test func zoomTwoRegion() {
        #expect(ZWORegion.centered(sensorWidth: 3840, sensorHeight: 2160, zoom: 2)
                == ZWORegion(x: 960, y: 540, width: 1920, height: 1080, downscale: 2))
    }

    /// The zoom becomes 1 or 2.
    @Test func zoomSnapsToOneOrTwo() {
        #expect(ZWORegion.snappedZoom(0.5) == 1)
        #expect(ZWORegion.snappedZoom(1.49) == 1)
        #expect(ZWORegion.snappedZoom(1.5) == 2)
        #expect(ZWORegion.snappedZoom(4) == 2)
        #expect(ZWORegion.centered(sensorWidth: 3840, sensorHeight: 2160, zoom: 1.4)
                == ZWORegion.centered(sensorWidth: 3840, sensorHeight: 2160, zoom: 1))
        #expect(ZWORegion.centered(sensorWidth: 3840, sensorHeight: 2160, zoom: 3)
                == ZWORegion.centered(sensorWidth: 3840, sensorHeight: 2160, zoom: 2))
    }

    /// Every zoom gives a region that lies on the sensor and that cameras accept.
    @Test func zoomSweepStaysValid() {
        for (sw, sh) in [(3840, 2160), (4144, 2822), (1936, 1096), (3008, 3008)] {
            for i in 0...30 {
                let zoom = 1 + Double(i) * 0.1
                let r = ZWORegion.centered(sensorWidth: sw, sensorHeight: sh, zoom: zoom)
                #expect(r.x % 2 == 0 && r.y % 2 == 0 && r.width % 8 == 0 && r.height % 2 == 0)
                #expect(r.x >= 0 && r.y >= 0 && r.x + r.width <= sw && r.y + r.height <= sh)
                #expect(r.width > 0 && r.height > 0)
            }
        }
    }

    /// Mount calibration scales its responses by zoom, so pixel scale must be proportional to
    /// zoom: the region shrinks by the zoom while the output frame keeps its size.
    @Test func frameSizeIsConstantAndScaleFollowsZoom() {
        for (sw, sh) in [(3840, 2160), (4144, 2822), (1936, 1096), (3008, 3008)] {
            let one = ZWORegion.centered(sensorWidth: sw, sensorHeight: sh, zoom: 1)
            let two = ZWORegion.centered(sensorWidth: sw, sensorHeight: sh, zoom: 2)
            #expect(one.downscale == 4 && two.downscale == 2)
            #expect(one.width == sw && two.width * 2 == sw)
            #expect(one.width / one.downscale == two.width / two.downscale)
            #expect(one.height / one.downscale == two.height / two.downscale)
            // Output pixels per sensor pixel: 1/4 at 1×, 1/2 at 2×.
            let scale1 = Double(one.width / one.downscale) / Double(one.width)
            let scale2 = Double(two.width / two.downscale) / Double(two.width)
            #expect(scale2 == 2 * scale1)
        }
    }

    /// Converts a frame.
    /// - Parameters:
    ///   - px: The pixels, row by row.
    ///   - w: The frame's width.
    ///   - h: The frame's height.
    ///   - down: The size of a block.
    ///   - bits: How many bits carry the brightness.
    /// - Returns: The image.
    private func convert(_ px: [UInt16], w: Int, h: Int, down: Int, bits: Int = 16) -> LumaImage {
        px.withUnsafeBufferPointer {
            ZWOFrameConverter.luma(raw16: $0, width: w, height: h, downscale: down, significantBits: bits)
        }
    }

    /// Blocks are averaged.
    @Test func averagesBlocks() {
        let img = convert([UInt16](repeating: 0x8000, count: 32), w: 8, h: 4, down: 4)
        #expect(img.width == 2 && img.height == 1)
        #expect(img.pixels == [128, 128])
    }

    /// The brightness is taken from the bits that carry it.
    @Test func shiftsBySignificantBits() {
        let img = convert([UInt16](repeating: 0x0800, count: 32), w: 8, h: 4, down: 4, bits: 12)
        #expect(img.pixels == [128, 128])
    }

    /// A block that is half bright gives the middle.
    @Test func mixedBlockAveragesToMidpoint() {
        var px = [UInt16](repeating: 0, count: 16)
        for i in 0..<8 { px[i] = 0xFFFF }
        let img = convert(px, w: 4, h: 4, down: 4)
        #expect(img.pixels == [127])
    }

    /// Values above the range become white.
    @Test func clampsOverrange() {
        let img = convert([UInt16](repeating: 0xFFFF, count: 16), w: 4, h: 4, down: 4, bits: 12)
        #expect(img.pixels == [255])
    }

    /// Rows and columns left over are dropped.
    @Test func dropsRemainder() {
        let img = convert([UInt16](repeating: 0, count: 10 * 6), w: 10, h: 6, down: 4)
        #expect(img.width == 2 && img.height == 1)
    }

    /// A full sensor's frame gets the size for the analysis.
    @Test func fullSensorFrameSize() {
        let px = [UInt16](repeating: 1000, count: 3840 * 2160)
        let img = convert(px, w: 3840, h: 2160, down: 4)
        #expect(img.width == 960 && img.height == 540)
    }
}

// MARK: - ZWOFrameSource

/// A ZWO driver that returns frames immediately, records calls, and can be told to fail.
/// With `gated`, reads block (on a semaphore, not a sleep) until `releaseGate()`.
final class FakeZWODriver: ZWOCameraDriver, @unchecked Sendable {
    struct State {
        var openError: Error?
        /// The read with this 1-based index throws `readError` (camera unplugged).
        var throwOnRead: Int?
        var readError: ZWOCameraError
        var gated = false
        /// Reads blocked on the gate.
        var gateWaiters = 0
        var reads = 0
        var opens = 0
        var closes = 0
        /// "open" / "close" in call order.
        var events: [String] = []
        var regions: [ZWORegion] = []
        var exposures: [(seconds: Double, gain: Int)] = []
        var timeouts: [Double] = []
        var videoStarts = 0
        /// Set while a driver call is running, to catch concurrent calls.
        var busy = false
        var overlapped = false
    }

    let info: ZWOCameraInfo
    let state: Mutex<State>
    private let gate = DispatchSemaphore(value: 0)
    /// Yields each time a read begins.
    let readsStarted: AsyncStream<Void>
    private let readStarted: AsyncStream<Void>.Continuation

    /// An imitation driver.
    /// - Parameters:
    ///   - width: The sensor's width.
    ///   - height: The sensor's height.
    ///   - gainRange: Its gains in 0.1 dB steps.
    ///   - exposureRange: Its exposure times in seconds.
    ///   - openError: What opening throws, or nil.
    ///   - throwOnRead: Which read fails, counted from 1, or nil for none.
    ///   - readError: What that read throws.
    ///   - gated: Whether reads wait until the test lets them.
    init(width: Int = 640, height: Int = 360, gainRange: ClosedRange<Int> = 0...600,
         exposureRange: ClosedRange<Double> = 0.000032...2000, openError: Error? = nil,
         throwOnRead: Int? = nil, readError: ZWOCameraError = .sdk("camera removed"), gated: Bool = false) {
        info = ZWOCameraInfo(name: "Fake ASI", sensorWidth: width, sensorHeight: height,
                             gainRange: gainRange, exposureRange: exposureRange)
        state = Mutex(State(openError: openError, throwOnRead: throwOnRead, readError: readError, gated: gated))
        (readsStarted, readStarted) = AsyncStream.makeStream(of: Void.self, bufferingPolicy: .bufferingNewest(1))
    }

    /// Lets every blocked read (and all later reads) through.
    func releaseGate() {
        let waiters = state.withLock { s in
            s.gated = false
            defer { s.gateWaiters = 0 }
            return s.gateWaiters
        }
        for _ in 0..<waiters { gate.signal() }
    }

    /// Notes that a call began, and whether another was still under way.
    private func enter() {
        state.withLock { s in
            if s.busy { s.overlapped = true }
            s.busy = true
        }
    }

    /// Notes that a call has ended.
    private func leave() { state.withLock { $0.busy = false } }

    /// Runs one driver call, noting whether another call was still in progress.
    /// - Parameter body: The call.
    /// - Returns: What `body` returns.
    /// - Throws: Whatever `body` throws.
    private func call<T>(_ body: (inout State) throws -> T) rethrows -> T {
        enter()
        defer { leave() }
        return try state.withLock { try body(&$0) }
    }

    /// Opens the imitation camera.
    /// - Returns: What it reports about itself.
    /// - Throws: The error the test asked for.
    func open() throws -> ZWOCameraInfo {
        try call { s in
            s.opens += 1
            s.events.append("open")
            if let e = s.openError { throw e }
            return info
        }
    }

    /// Notes the region.
    /// - Parameter r: The region.
    /// - Throws: Nothing; the protocol allows it.
    func setRegion(_ r: ZWORegion) throws { call { $0.regions.append(r) } }
    /// Notes the exposure and the gain.
    /// - Parameters:
    ///   - seconds: The exposure time.
    ///   - gain: The gain.
    /// - Throws: Nothing; the protocol allows it.
    func setExposure(seconds: Double, gain: Int) throws { call { $0.exposures.append((seconds, gain)) } }
    /// Counts the call.
    /// - Throws: Nothing; the protocol allows it.
    func startVideo() throws { call { $0.videoStarts += 1 } }

    /// Gives a frame of a single brightness, waiting first when the test wants that.
    /// - Parameters:
    ///   - buffer: Gets the pixels.
    ///   - timeout: Seconds to wait.
    /// - Returns: Whether there was a frame.
    /// - Throws: The error the test asked for.
    func readFrame(into buffer: UnsafeMutableBufferPointer<UInt16>, timeout: Double) throws -> Bool {
        enter()
        defer { leave() }
        readStarted.yield()
        let blocked = state.withLock { s in
            if s.gated { s.gateWaiters += 1 }
            return s.gated
        }
        if blocked { gate.wait() }
        return try state.withLock { s in
            s.reads += 1
            s.timeouts.append(timeout)
            if let n = s.throwOnRead, s.reads >= n { throw s.readError }
            buffer.update(repeating: 0x8000)
            return true
        }
    }

    /// Counts the call.
    func close() {
        call { s in
            s.closes += 1
            s.events.append("close")
        }
    }
}

/// The first frame satisfying `condition` within `limit` frames; records an issue instead of hanging.
/// - Parameters:
///   - it: The frames.
///   - limit: How many frames to look at. Valid range: above 0.
///   - sourceLocation: Where to report a failure.
///   - condition: What the frame must be like.
/// - Returns: The frame, or nil when there was none.
private func frame(from it: inout AsyncStream<CapturedFrame>.Iterator, within limit: Int = 2000,
                   sourceLocation: SourceLocation = #_sourceLocation,
                   where condition: (CapturedFrame) -> Bool = { _ in true }) async -> CapturedFrame? {
    for _ in 0..<limit {
        guard let f = await it.next() else {
            Issue.record("stream ended early", sourceLocation: sourceLocation)
            return nil
        }
        if condition(f) { return f }
    }
    Issue.record("condition not met within \(limit) frames", sourceLocation: sourceLocation)
    return nil
}

struct ZWOFrameSourceTests {
    /// Starting without a camera throws.
    @Test func startThrowsWhenNoCamera() async {
        let source = ZWOFrameSource(driver: FakeZWODriver(openError: ZWOCameraError.noCamera))
        await #expect(throws: ZWOCameraError.self) {
            _ = try await source.start(settings: CameraSettings())
        }
        #expect(ZWOCameraError.noCamera.errorDescription == "No camera found. Plug a ZWO or USB camera into this Mac and try again.")
    }

    /// A camera with gain says so.
    @Test func startReportsGainCapabilities() async throws {
        let source = ZWOFrameSource(driver: FakeZWODriver())
        let start = try await source.start(settings: CameraSettings())
        let caps = start.capabilities
        #expect(caps.sensitivity == .gain)
        #expect(caps.isoRange.lowerBound == 100)
        #expect(abs(caps.isoRange.upperBound - ZWOGain.isoEquivalent(gain: 600)) < 1e-9)
        #expect(caps.exposureRange.upperBound == 5)
        #expect(caps.exposureRange.lowerBound == 0.000032)
        #expect(caps.lenses == [.wide])
        #expect(caps.zoomRange == 1...2)
        #expect(caps.supportsFocusLock == false)
        await source.stop()
    }

    /// Frames have the size for the analysis.
    @Test func emitsFramesAtAnalysisSize() async throws {
        let source = ZWOFrameSource(driver: FakeZWODriver(width: 3840, height: 2160))
        let start = try await source.start(settings: CameraSettings())
        var it = start.frames.makeAsyncIterator()
        let first = try #require(await frame(from: &it))
        #expect(first.image.width == 960 && first.image.height == 540)
        #expect(first.image.pixels.first == 128)
        let next = try #require(await frame(from: &it))
        #expect(next.timestamp >= first.timestamp)
        await source.stop()
    }

    /// Another zoom changes the next frame's size.
    @Test func zoomChangeResizesNextFrame() async throws {
        let driver = FakeZWODriver(width: 3840, height: 2160)
        let source = ZWOFrameSource(driver: driver)
        let start = try await source.start(settings: CameraSettings())
        var it = start.frames.makeAsyncIterator()
        _ = await frame(from: &it)

        var s = CameraSettings()
        s.zoom = 2
        let (applied, _) = try await source.apply(s)
        #expect(applied.zoom == 2)
        // Frames already queued may be from the old region; wait for the driver to see the new one.
        _ = await frame(from: &it) { _ in driver.state.withLock { $0.regions.last?.width == 1920 } }
        let zoomed = try #require(await frame(from: &it))
        #expect(zoomed.image.width == 960 && zoomed.image.height == 540)
        #expect(driver.state.withLock { $0.regions.last } == ZWORegion(x: 960, y: 540, width: 1920, height: 1080, downscale: 2))

        // Back to (snapped) 1×: the whole sensor again, same frame size.
        s.zoom = 1.3
        let (back, _) = try await source.apply(s)
        #expect(back.zoom == 1)
        _ = await frame(from: &it) { _ in driver.state.withLock { $0.regions.last?.width == 3840 } }
        let full = try #require(await frame(from: &it))
        #expect(full.image.width == 960 && full.image.height == 540)
        await source.stop()
        #expect(driver.state.withLock { $0.overlapped } == false)
    }

    /// Starting returns the zoom that is used.
    @Test func startReturnsSnappedZoom() async throws {
        let driver = FakeZWODriver(width: 3840, height: 2160)
        let source = ZWOFrameSource(driver: driver)
        var s = CameraSettings()
        s.zoom = 1.8
        let start = try await source.start(settings: s)
        #expect(start.settings.zoom == 2)
        #expect(driver.state.withLock { $0.regions.last?.downscale } == 2)
        // A zoom that snaps to the one in use doesn't change the region.
        s.zoom = 1.9
        let (applied, _) = try await source.apply(s)
        #expect(applied.zoom == 2)
        var it = start.frames.makeAsyncIterator()
        _ = await frame(from: &it)
        _ = await frame(from: &it)
        #expect(driver.state.withLock { $0.regions.count } == 1)
        await source.stop()
    }

    /// Settings with the same zoom leave the region alone.
    @Test func applyOnlyChangesRegionWhenZoomChanges() async throws {
        let driver = FakeZWODriver()
        let source = ZWOFrameSource(driver: driver)
        let start = try await source.start(settings: CameraSettings())
        var it = start.frames.makeAsyncIterator()
        var s = CameraSettings()
        s.exposureDuration = 0.5
        _ = try await source.apply(s)
        _ = await frame(from: &it) { _ in driver.state.withLock { $0.exposures.last?.seconds == 0.5 } }
        _ = await frame(from: &it)
        #expect(driver.state.withLock { $0.regions.count } == 1)
        // Read timeout = exposure × 2 + 0.5 s.
        #expect(driver.state.withLock { $0.timeouts.last } == 1.5)
        await source.stop()
    }

    /// The ISO becomes the right gain.
    @Test func applyConvertsISOToGain() async throws {
        let driver = FakeZWODriver()
        let source = ZWOFrameSource(driver: driver)
        let start = try await source.start(settings: CameraSettings())
        var it = start.frames.makeAsyncIterator()
        var s = CameraSettings()
        s.iso = 1000
        let (applied, caps) = try await source.apply(s)
        #expect(applied.iso == 1000)
        #expect(caps.sensitivity == .gain)
        _ = await frame(from: &it) { _ in driver.state.withLock { $0.exposures.last?.gain == 200 } }
        #expect(driver.state.withLock { $0.exposures.last?.gain } == 200)
        await source.stop()
    }

    /// The gain stays within the camera's range.
    @Test func gainIsClampedToCameraRange() async throws {
        let driver = FakeZWODriver(gainRange: 0...100)
        let source = ZWOFrameSource(driver: driver)
        var s = CameraSettings()
        s.iso = 100_000
        let start = try await source.start(settings: s)
        #expect(start.settings.iso <= start.capabilities.isoRange.upperBound)
        #expect(driver.state.withLock { $0.exposures.last?.gain } == 100)
        await source.stop()
    }

    /// The frames end when the camera fails.
    @Test func streamEndsWhenCameraDisconnects() async throws {
        let driver = FakeZWODriver(throwOnRead: 3)
        let source = ZWOFrameSource(driver: driver)
        let start = try await source.start(settings: CameraSettings())
        var count = 0
        for await _ in start.frames {
            count += 1
            if count > 2 { break }
        }
        #expect(count <= 2)
        #expect(source.lastError as? ZWOCameraError == .sdk("camera removed"))
        await source.stop()
        #expect(driver.state.withLock { $0.closes } == 1)
        #expect(source.lastError == nil)
    }

    /// The error says that the camera was unplugged.
    @Test func lastErrorKeepsUnplugged() async throws {
        // The reads wait until the first check is done; otherwise the camera could fail before it.
        let driver = FakeZWODriver(throwOnRead: 2, readError: .unplugged, gated: true)
        let source = ZWOFrameSource(driver: driver)
        let start = try await source.start(settings: CameraSettings())
        #expect(source.lastError == nil)
        driver.releaseGate()
        for await _ in start.frames {}
        let error = try #require(source.lastError as? ZWOCameraError)
        #expect(error == .unplugged)
        #expect(error.isCameraMissing)
        #expect(error.localizedDescription == "The camera was unplugged.")
        await source.stop()
    }

    /// A normal stop leaves no error.
    @Test func lastErrorIsNilAfterNormalStop() async throws {
        let source = ZWOFrameSource(driver: FakeZWODriver())
        let start = try await source.start(settings: CameraSettings())
        var it = start.frames.makeAsyncIterator()
        _ = await frame(from: &it)
        #expect(source.lastError == nil)
        await source.stop()
        #expect(source.lastError == nil)
    }

    /// Only a missing camera is worth trying again.
    @Test func onlyMissingCamerasAreWorthRetrying() {
        #expect(ZWOCameraError.noCamera.isCameraMissing)
        #expect(ZWOCameraError.unplugged.isCameraMissing)
        #expect(!ZWOCameraError.sdk("ASI error 5").isCameraMissing)
        #expect(!ZWOCameraError.sdk("The camera was unplugged.").isCameraMissing)
        #expect(ZWOCameraError.unplugged != .sdk("The camera was unplugged."))
    }

    /// Stopping closes the camera.
    @Test func stopClosesDriver() async throws {
        let driver = FakeZWODriver()
        let source = ZWOFrameSource(driver: driver)
        let start = try await source.start(settings: CameraSettings())
        var it = start.frames.makeAsyncIterator()
        _ = await frame(from: &it)
        await source.stop()
        #expect(driver.state.withLock { $0.closes } == 1)
        // The stream finishes (at most one buffered frame remains).
        var remaining = 0
        while await it.next() != nil, remaining < 10 { remaining += 1 }
        #expect(remaining <= 1)
        #expect(driver.state.withLock { $0.overlapped } == false)
    }

    /// Starting again reopens the camera and ends the old frames.
    @Test func restartReopensAndFinishesOldStream() async throws {
        let driver = FakeZWODriver()
        let source = ZWOFrameSource(driver: driver)
        let first = try await source.start(settings: CameraSettings())
        let second = try await source.start(settings: CameraSettings())
        var old = 0
        for await _ in first.frames {
            old += 1
            if old > 1 { break }
        }
        #expect(old <= 1)
        var it = second.frames.makeAsyncIterator()
        #expect(await frame(from: &it) != nil)
        await source.stop()
        #expect(driver.state.withLock { ($0.opens, $0.closes) } == (2, 2))
    }

    /// A stop still waiting for a read must hold off a concurrent start's `open()`, and the
    /// old run's `close()` must land before it.
    @Test func startWaitsForStoppingRead() async throws {
        let driver = FakeZWODriver(gated: true)
        let source = ZWOFrameSource(driver: driver)
        let first = try await source.start(settings: CameraSettings())
        var reads = driver.readsStarted.makeAsyncIterator()
        _ = await reads.next() // the capture thread is now blocked inside readFrame

        let stopping = Task { await source.stop() }
        // stop() finishes the old stream before it waits for the thread.
        var oldFrames = first.frames.makeAsyncIterator()
        #expect(await oldFrames.next() == nil)

        let starting = Task { try await source.start(settings: CameraSettings()) }
        for _ in 0..<200 { await Task.yield() }
        #expect(driver.state.withLock { $0.opens } == 1)

        driver.releaseGate()
        await stopping.value
        let second = try await starting.value
        var it = second.frames.makeAsyncIterator()
        #expect(await frame(from: &it) != nil)
        await source.stop()
        #expect(driver.state.withLock { $0.overlapped } == false)
        #expect(driver.state.withLock { $0.events } == ["open", "close", "open", "close"])
    }
}
