import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

/// What was going on when a frame was recorded.
public struct RecordedFrame: Codable, Sendable, Equatable {
    public var index: Int
    /// Seconds since the recording started.
    public var time: Double
    public var file: String
    public var analysisMode: AnalysisMode
    public var cameraSettings: CameraSettings
    /// The analysis the app made at the time (for comparison after tuning).
    public var result: AnalysisResult

    public init(index: Int, time: Double, file: String, analysisMode: AnalysisMode,
                cameraSettings: CameraSettings, result: AnalysisResult) {
        self.index = index
        self.time = time
        self.file = file
        self.analysisMode = analysisMode
        self.cameraSettings = cameraSettings
        self.result = result
    }
}

/// Describes a recording (`recording.json` in its folder).
public struct RecordingInfo: Codable, Sendable, Equatable {
    public var appVersion: String
    public var device: String
    public var observingMode: ObservingMode
    public var usesSimulatedStar: Bool
    public var started: Date

    public init(appVersion: String, device: String, observingMode: ObservingMode, usesSimulatedStar: Bool, started: Date = Date()) {
        self.appVersion = appVersion
        self.device = device
        self.observingMode = observingMode
        self.usesSimulatedStar = usesSimulatedStar
        self.started = started
    }
}

/// A folder of camera frames for tuning the analysis on real telescopes:
/// `recording.json`, `frames.jsonl` (one `RecordedFrame` per line) and `frame-00001.png` (8-bit gray).
public enum FrameRecording {
    public static let infoFile = "recording.json"
    public static let framesFile = "frames.jsonl"

    /// "2026-11-30 21.15.03"
    public static func folderName(for date: Date) -> String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyy-MM-dd HH.mm.ss"
        return f.string(from: date)
    }

    public static func encodePNG(_ image: LumaImage) -> Data? {
        let data = Data(image.pixels)
        guard let provider = CGDataProvider(data: data as CFData),
              let cg = CGImage(width: image.width, height: image.height, bitsPerComponent: 8, bitsPerPixel: 8,
                               bytesPerRow: image.width, space: CGColorSpaceCreateDeviceGray(),
                               bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.none.rawValue),
                               provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent)
        else { return nil }
        let out = NSMutableData()
        guard let dest = CGImageDestinationCreateWithData(out, UTType.png.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(dest, cg, nil)
        return CGImageDestinationFinalize(dest) ? out as Data : nil
    }

    public static func decodePNG(_ data: Data) -> LumaImage? {
        guard let src = CGImageSourceCreateWithData(data as CFData, nil),
              let cg = CGImageSourceCreateImageAtIndex(src, 0, nil) else { return nil }
        let w = cg.width, h = cg.height
        var pixels = [UInt8](repeating: 0, count: w * h)
        let ok = pixels.withUnsafeMutableBytes { buf -> Bool in
            guard let ctx = CGContext(data: buf.baseAddress, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w,
                                      space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue)
            else { return false }
            ctx.draw(cg, in: CGRect(x: 0, y: 0, width: w, height: h))
            return true
        }
        return ok ? LumaImage(width: w, height: h, pixels: pixels) : nil
    }

    /// Reads a recording folder.
    public static func load(_ folder: URL) throws -> (info: RecordingInfo?, frames: [(RecordedFrame, LumaImage)]) {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        let info = try? decoder.decode(RecordingInfo.self, from: Data(contentsOf: folder.appendingPathComponent(infoFile)))
        let lines = try String(contentsOf: folder.appendingPathComponent(framesFile), encoding: .utf8)
            .split(separator: "\n")
        var frames: [(RecordedFrame, LumaImage)] = []
        for line in lines where !line.isEmpty {
            let record = try decoder.decode(RecordedFrame.self, from: Data(line.utf8))
            let data = try Data(contentsOf: folder.appendingPathComponent(record.file))
            if let image = decodePNG(data) { frames.append((record, image)) }
        }
        return (info, frames)
    }
}

/// Writes a recording in the background, one frame at a time.
public final class FrameRecorder: @unchecked Sendable {
    public let folder: URL
    public static let maxFrames = 600
    /// Recording is capped to this rate; more frames add little for tuning.
    public static let maxFramesPerSecond = 3.0

    private let queue = DispatchQueue(label: "FrameRecorder", qos: .utility)
    private let started = Date()
    private var lastFrame: Date?
    // Accessed only from the caller's actor (the session).
    public private(set) var frameCount = 0

    /// Creates `<parent>/<date>/` and writes `recording.json`.
    public init(parent: URL, info: RecordingInfo) throws {
        folder = parent.appendingPathComponent(FrameRecording.folderName(for: info.started), isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        try encoder.encode(info).write(to: folder.appendingPathComponent(FrameRecording.infoFile))
        FileManager.default.createFile(atPath: folder.appendingPathComponent(FrameRecording.framesFile).path, contents: nil)
    }

    public var isFull: Bool { frameCount >= Self.maxFrames }

    /// Saves the frame unless the rate or size cap says to skip it. Returns true if it was accepted;
    /// a frame that then can't be written (a full disk) is left out of the recording.
    @discardableResult
    public func add(_ image: LumaImage, result: AnalysisResult, mode: AnalysisMode, settings: CameraSettings, now: Date = Date()) -> Bool {
        guard !isFull else { return false }
        if let last = lastFrame, now.timeIntervalSince(last) < 1 / Self.maxFramesPerSecond { return false }
        lastFrame = now
        frameCount += 1
        let record = RecordedFrame(
            index: frameCount, time: now.timeIntervalSince(started), file: String(format: "frame-%05d.png", frameCount),
            analysisMode: mode, cameraSettings: settings, result: result
        )
        let folder = self.folder
        queue.async {
            let picture = folder.appendingPathComponent(record.file)
            let encoder = JSONEncoder()
            encoder.outputFormatting = .sortedKeys
            guard let png = FrameRecording.encodePNG(image), var line = try? encoder.encode(record),
                  (try? png.write(to: picture, options: .atomic)) != nil else { return }
            line.append(0x0A)
            do {
                try Self.append(line, to: folder.appendingPathComponent(FrameRecording.framesFile))
            } catch {
                try? FileManager.default.removeItem(at: picture) // no line names it
            }
        }
        return true
    }

    /// Appends data to a file, all of it or nothing: half a line would make the recording unreadable.
    /// - Parameters:
    ///   - data: What to append.
    ///   - file: An existing file.
    /// - Throws: The system's error when the file can't be opened or written (a full disk, say).
    private static func append(_ data: Data, to file: URL) throws {
        let handle = try FileHandle(forWritingTo: file)
        defer { try? handle.close() }
        let end = try handle.seekToEnd()
        do {
            try handle.write(contentsOf: data)
        } catch {
            try? handle.truncate(atOffset: end)
            throw error
        }
    }

    /// Waits until everything queued is on disk.
    public func finish() async {
        await withCheckedContinuation { (cont: CheckedContinuation<Void, Never>) in
            queue.async { cont.resume() }
        }
    }
}
