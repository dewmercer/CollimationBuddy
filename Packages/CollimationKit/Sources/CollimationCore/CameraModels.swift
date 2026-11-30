import Foundation

public enum CameraLens: String, Codable, Sendable, CaseIterable, Identifiable {
    case wide
    case telephoto

    public var id: String { rawValue }
    public var title: String {
        switch self {
        case .wide: "Wide (1×)"
        case .telephoto: "Telephoto"
        }
    }
}

/// Manual camera settings for imaging a star through the eyepiece.
public struct CameraSettings: Codable, Sendable, Equatable {
    public var lens: CameraLens = .wide
    /// Exposure time, seconds.
    public var exposureDuration: Double = 1.0 / 30
    public var iso: Double = 400
    public var zoom: Double = 1
    /// Locked focus position, 0 (near) … 1 (far / about infinity).
    public var lensPosition: Double = 1

    public init() {}

    public static let `default` = CameraSettings()
}

/// What the active camera supports.
public struct CameraCapabilities: Codable, Sendable, Equatable {
    public var lenses: [CameraLens]
    public var exposureRange: ClosedRange<Double>
    public var isoRange: ClosedRange<Double>
    public var zoomRange: ClosedRange<Double>
    public var supportsFocusLock: Bool

    public init(
        lenses: [CameraLens],
        exposureRange: ClosedRange<Double>,
        isoRange: ClosedRange<Double>,
        zoomRange: ClosedRange<Double>,
        supportsFocusLock: Bool
    ) {
        self.lenses = lenses
        self.exposureRange = exposureRange
        self.isoRange = isoRange
        self.zoomRange = zoomRange
        self.supportsFocusLock = supportsFocusLock
    }

    public func clamped(_ s: CameraSettings) -> CameraSettings {
        var c = s
        if !lenses.contains(c.lens), let first = lenses.first { c.lens = first }
        c.exposureDuration = c.exposureDuration.clamped(to: exposureRange)
        c.iso = c.iso.clamped(to: isoRange)
        c.zoom = c.zoom.clamped(to: zoomRange)
        c.lensPosition = c.lensPosition.clamped(to: 0...1)
        return c
    }
}

extension Comparable {
    public func clamped(to r: ClosedRange<Self>) -> Self { min(max(self, r.lowerBound), r.upperBound) }
}
