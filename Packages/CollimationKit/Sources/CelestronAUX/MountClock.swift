import Foundation
import Synchronization

/// Time for the mount automation: real time in the app, virtual time in tests so that timed
/// moves are exact and the tests do not depend on how busy the machine is.
public protocol MountClock: Sendable {
    /// Seconds since an arbitrary origin.
    var now: Double { get }
    func sleep(_ seconds: Double) async throws
}

/// The real, monotonic clock.
public struct SystemMountClock: MountClock {
    private let origin = ContinuousClock.now

    public init() {}

    public var now: Double { (ContinuousClock.now - origin) / .seconds(1) }

    public func sleep(_ seconds: Double) async throws {
        try await Task.sleep(for: .seconds(max(0, seconds)))
    }
}

/// Virtual time for tests: `sleep` advances the clock by exactly the time asked for and
/// returns at once, so a timed move lasts exactly as long as requested.
public final class VirtualMountClock: MountClock {
    private let time = Mutex(0.0)

    public init() {}

    public var now: Double { time.withLock { $0 } }

    public func sleep(_ seconds: Double) async throws {
        try Task.checkCancellation()
        time.withLock { $0 += max(0, seconds) }
        await Task.yield()
        try Task.checkCancellation()
    }

    /// Moves time on without sleeping (e.g. to let a jog's dead-man timeout expire).
    public func advance(_ seconds: Double) {
        time.withLock { $0 += max(0, seconds) }
    }
}
