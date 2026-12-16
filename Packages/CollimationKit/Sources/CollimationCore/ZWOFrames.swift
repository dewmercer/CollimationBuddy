import Foundation

/// A sensor region of interest plus the integer downscale applied to it.
public struct ZWORegion: Equatable, Sendable {
    public var x: Int
    public var y: Int
    public var width: Int
    public var height: Int
    public var downscale: Int

    public init(x: Int, y: Int, width: Int, height: Int, downscale: Int) {
        self.x = x
        self.y = y
        self.width = width
        self.height = height
        self.downscale = downscale
    }

    /// The zooms a ZWO camera offers: 1× (the whole sensor) and 2× (its centre).
    public static let zoomRange: ClosedRange<Double> = 1...2

    /// The nearest offered zoom: 1 or 2.
    public static func snappedZoom(_ zoom: Double) -> Double {
        zoom >= 1.5 ? 2 : 1
    }

    /// A region centred on the sensor for a zoom factor (snapped to 1 or 2). The downscale is
    /// 4 ÷ zoom, so frames are always about a quarter of the sensor's size (960×540 for a
    /// 3840×2160 sensor) and the image scale is proportional to zoom. Width is a multiple of
    /// 8, height a multiple of 2, and the origin is even so the Bayer pattern stays aligned.
    public static func centered(sensorWidth: Int, sensorHeight: Int, zoom: Double) -> ZWORegion {
        let z = Int(snappedZoom(zoom))
        let w = min(sensorWidth, max(8, sensorWidth / z / 8 * 8))
        let h = min(sensorHeight, max(4, sensorHeight / z / 2 * 2))
        let x = (sensorWidth - w) / 2 / 2 * 2
        let y = (sensorHeight - h) / 2 / 2 * 2
        return ZWORegion(x: x, y: y, width: w, height: h, downscale: 4 / z)
    }
}

public enum ZWOFrameConverter {
    /// Converts a RAW16 Bayer frame to 8-bit luminance by averaging each `downscale`×`downscale`
    /// block (an even block covers whole RGGB cells). Rows/columns left over are dropped.
    public static func luma(raw16: UnsafeBufferPointer<UInt16>, width: Int, height: Int,
                            downscale: Int, significantBits: Int = 16) -> LumaImage {
        let f = max(1, downscale)
        let w = width / f, h = height / f
        precondition(w > 0 && h > 0 && raw16.count >= width * height)
        let n = UInt64(f * f)
        let shift = UInt64(max(0, significantBits - 8))
        var out = [UInt8](repeating: 0, count: w * h)
        out.withUnsafeMutableBufferPointer { dst in
            for oy in 0..<h {
                for ox in 0..<w {
                    var sum: UInt64 = 0
                    for dy in 0..<f {
                        let row = raw16.baseAddress! + (oy * f + dy) * width + ox * f
                        for dx in 0..<f { sum &+= UInt64(row[dx]) }
                    }
                    dst[oy * w + ox] = UInt8(min(255, (sum / n) >> shift))
                }
            }
        }
        return LumaImage(width: w, height: h, pixels: out)
    }
}
