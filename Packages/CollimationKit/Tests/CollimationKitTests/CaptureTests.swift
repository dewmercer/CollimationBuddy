import Foundation
import Testing
@testable import CollimationCore

struct LumaPlaneTests {
    @Test func downscalesPaddedPlane() {
        // 4×2 image with 6 bytes per row (2 bytes of padding).
        let bytes: [UInt8] = [10, 20, 30, 40, 99, 99,
                              30, 40, 50, 60, 99, 99]
        let img = bytes.withUnsafeBytes {
            LumaImage(width: 4, height: 2, bytesPerRow: 6, base: $0, downscale: 2)
        }
        #expect(img.width == 2 && img.height == 1)
        #expect(img.pixels == [25, 45])

        let full = bytes.withUnsafeBytes { LumaImage(width: 4, height: 2, bytesPerRow: 6, base: $0) }
        #expect(full.pixels == [10, 20, 30, 40, 30, 40, 50, 60])
    }
}

struct ExposureAssistantTests {
    let caps = CameraCapabilities(
        lenses: [.wide], exposureRange: 0.001...1, isoRange: 50...3200, zoomRange: 1...5, supportsFocusLock: true
    )

    func result(peak: Double, quality: AnalysisQuality = []) -> AnalysisResult {
        AnalysisResult(mode: .coarse, quality: quality, imageWidth: 10, imageHeight: 10,
                       background: 10, peak: peak, starCenter: nil, starRadius: nil,
                       saturatedFraction: 0, coarse: nil, fine: nil)
    }

    @Test func leavesGoodExposureAlone() {
        #expect(ExposureAssistant.suggest(current: .default, capabilities: caps, result: result(peak: 200)) == nil)
    }

    @Test func dimStarLengthensExposureBeforeISO() throws {
        let s = try #require(ExposureAssistant.suggest(current: .default, capabilities: caps, result: result(peak: 60)))
        #expect(s.exposureDuration > CameraSettings.default.exposureDuration)
        #expect(s.iso == CameraSettings.default.iso)
    }

    @Test func dimStarRaisesISOAtMaxExposure() throws {
        var cur = CameraSettings.default
        cur.exposureDuration = 0.25
        let s = try #require(ExposureAssistant.suggest(current: cur, capabilities: caps, result: result(peak: 60)))
        #expect(s.exposureDuration == 0.25)
        #expect(s.iso > cur.iso)
    }

    @Test func saturatedStarLowersISOFirst() throws {
        var cur = CameraSettings.default
        cur.iso = 1600
        let s = try #require(ExposureAssistant.suggest(current: cur, capabilities: caps,
                                                       result: result(peak: 255, quality: .saturated)))
        #expect(s.iso < 1600)
        #expect(s.exposureDuration == cur.exposureDuration)
    }

    @Test func convergesOnSyntheticStar() async throws {
        let source = SyntheticFrameSource()
        var settings = CameraSettings.default
        settings.exposureDuration = 0.005
        let start = try await source.start(settings: settings)
        settings = start.settings
        var iterator = start.frames.makeAsyncIterator()
        var last: AnalysisResult?
        for _ in 0..<15 {
            guard let frame = await iterator.next() else { break }
            let r = RingAnalyzer.analyze(frame.image)
            last = r
            if let next = ExposureAssistant.suggest(current: settings, capabilities: start.capabilities, result: r) {
                settings = try await source.apply(next).0
                _ = await iterator.next() // discard a frame rendered with the old settings
            } else if r.isUsable {
                break
            }
        }
        await source.stop()
        let r = try #require(last)
        #expect(r.isUsable)
        #expect(abs(r.peak - 200) < 40)
    }
}

struct SyntheticFrameSourceTests {
    @Test func producesAnalyzableFramesThatFollowTheScene() async throws {
        var scene = SyntheticFrameSource.Scene()
        scene.shadowOffset = Point2(5, 0)
        scene.seeingJitter = 0
        scene.framesPerSecond = 100
        let source = SyntheticFrameSource(scene: scene)
        let start = try await source.start(settings: .default)
        var it = start.frames.makeAsyncIterator()
        let r1 = RingAnalyzer.analyze(try #require(await it.next()).image)
        #expect((try #require(r1.coarse).offset - Point2(5, 0)).length < 0.5)

        await source.moveShadow(by: Point2(-5, 3))
        await source.moveStar(by: Point2(40, 0))
        _ = await it.next()
        let r2 = RingAnalyzer.analyze(try #require(await it.next()).image)
        await source.stop()
        #expect((try #require(r2.coarse).offset - Point2(0, 3)).length < 0.5)
        #expect((try #require(r2.starOffsetFromFrameCenter) - Point2(40, 0)).length < 0.5)
    }
}
