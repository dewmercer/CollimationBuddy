// Packages/CollimationKit/Tests/CollimationKitTests/RecordingTests.swift
//
// Purpose:
//   Tests for recording frames, reading them back and the report.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation
import Testing

    /// Draws a star.
    /// - Parameters:
    ///   - shadow: The shadow's offset in pixels.
    ///   - seed: The noise's seed.
    /// - Returns: The picture.
@Suite struct RecordingTests {
    func render(shadow: Point2, seed: UInt64) -> LumaImage {
        var star = StarRenderer.Defocused()
        star.width = 480
        star.height = 270
        star.center = Point2(240, 135)
        star.outerRadius = 70
        star.innerRadius = 25
        star.shadowOffset = shadow
        star.seed = seed
        return StarRenderer.render(star)
    }

    /// A frame saved as PNG comes back exactly.
    @Test func pngRoundTripIsExact() throws {
        let image = render(shadow: Point2(3, 0), seed: 1)
        let png = try #require(FrameRecording.encodePNG(image))
        let back = try #require(FrameRecording.decodePNG(png))
        #expect(back == image)
    }

    /// A recording can be made, read and analyzed again.
    @Test func recordsAndReplays() async throws {
        let parent = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: parent) }
        let recorder = try FrameRecorder(
            parent: parent,
            info: RecordingInfo(appVersion: "test", device: "test", observingMode: .day, usesSimulatedStar: true)
        )
        // 8 s at 10 fps with a well-collimated star (offset 0.7% of R); the recorder keeps 3 fps.
        let start = Date()
        var kept = 0
        for i in 0..<80 {
            let image = render(shadow: Point2(0.5, 0), seed: UInt64(i))
            let result = RingAnalyzer.analyze(image, mode: .coarse)
            if recorder.add(image, result: result, mode: .coarse, settings: CameraSettings(), now: start + Double(i) / 10) {
                kept += 1
            }
        }
        await recorder.finish()
        #expect(kept == 20) // every 4th frame: 0.4 s apart is the first gap ≥ 1/3 s

        let (info, frames) = try FrameRecording.load(recorder.folder)
        #expect(info?.observingMode == .day)
        #expect(frames.count == 20)

        let report = RecordingReport.make(frames)
        let coarse = try #require(report.summaries.first)
        #expect(coarse.usable == 20)
        #expect(abs(try #require(coarse.median) - 0.5 / 70) < 0.004)
        #expect(coarse.wouldDeclareCollimated[.standard] == true)
        #expect(coarse.maxChangeFromRecorded ?? 1 < 1e-9) // same analyzer, same pixels
        #expect(report.text(perFrame: true).contains("would show Collimated"))
    }

    /// A picture that can't be saved (a full disk, say) must not leave a line behind that names
    /// it: the whole recording could then not be read.
    @Test func aPictureThatCannotBeSavedIsLeftOut() async throws {
        let parent = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: parent) }
        let recorder = try FrameRecorder(
            parent: parent,
            info: RecordingInfo(appVersion: "test", device: "test", observingMode: .day, usesSimulatedStar: true)
        )
        let image = render(shadow: Point2(0, 0), seed: 1)
        let result = RingAnalyzer.analyze(image, mode: .coarse)
        let start = Date()
        recorder.add(image, result: result, mode: .coarse, settings: CameraSettings(), now: start)
        await recorder.finish()
        // The second picture's name is taken by a folder, so it can't be written.
        let taken = recorder.folder.appendingPathComponent("frame-00002.png/x")
        try FileManager.default.createDirectory(at: taken, withIntermediateDirectories: true)
        recorder.add(image, result: result, mode: .coarse, settings: CameraSettings(), now: start + 1)
        recorder.add(image, result: result, mode: .coarse, settings: CameraSettings(), now: start + 2)
        await recorder.finish()
        #expect(try FrameRecording.load(recorder.folder).frames.map(\.0.index) == [1, 3])
    }

    /// The report shows a telescope that is out of collimation.
    @Test func reportShowsMiscollimation() async throws {
        let frames = (0..<20).map { i -> (RecordedFrame, LumaImage) in
            let image = render(shadow: Point2(5, 2), seed: UInt64(i))
            let r = RingAnalyzer.analyze(image, mode: .coarse)
            return (RecordedFrame(index: i + 1, time: Double(i) / 3, file: "", analysisMode: .coarse,
                                  cameraSettings: CameraSettings(), result: r), image)
        }
        let s = try #require(RecordingReport.make(frames).summaries.first)
        #expect(s.wouldDeclareCollimated.values.allSatisfy { !$0 })
        #expect(s.underThreshold[.relaxed] == 0)
    }
}
