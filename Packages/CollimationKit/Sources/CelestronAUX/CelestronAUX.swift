import CollimationCore
import Foundation

/// Celestron AUX-bus protocol over SkyPortal WiFi (Direct mode: 1.2.3.4:2000).
public enum CelestronAUX {
    public static let defaultHost = "1.2.3.4"
    public static let defaultPort: UInt16 = 2000
}

public enum MountError: LocalizedError, Equatable {
    case notConnected
    case connectionFailed(String)
    case timeout(String)

    public var errorDescription: String? {
        switch self {
        case .notConnected: "The mount is not connected."
        case .connectionFailed(let why): "Could not connect to SkyPortal: \(why)"
        case .timeout(let what): "The mount did not answer (\(what))."
        }
    }
}

/// A telescope mount the app can drive.
public protocol MountController: AnyObject, Sendable {
    /// Diagnostic log of everything sent and received.
    var log: AsyncStream<MountLogEntry> { get }
    /// Yields a reason when an established connection drops by itself (not after `disconnect()`).
    var connectionLost: AsyncStream<String> { get }
    /// Connects and checks both motors answer; returns a short description (e.g. firmware).
    func connect() async throws -> String
    func disconnect() async
    /// Starts moving an axis at a hand-control rate (1…9) until `stop`.
    func move(_ axis: MountAxis, _ direction: MoveDirection, rate: Int) async throws
    func stop(_ axis: MountAxis) async throws
    /// Best-effort stop of both axes; never throws.
    func stopAll() async
    /// Sets both axes' tracking (guide) rates to zero, for a fixed artificial star.
    func stopTracking() async throws
    /// Axis positions as fractions of a turn (diagnostics).
    func positions() async throws -> [MountAxis: Double]
    /// Starts turning an axis at full speed to a position (a fraction of a turn); returns at once.
    func goto(_ axis: MountAxis, position: Double) async throws
    /// True once the axis has finished its goto (or is not slewing).
    func isSlewDone(_ axis: MountAxis) async throws -> Bool
    /// A cheap request that checks the mount still answers (not logged).
    func ping() async throws
}
