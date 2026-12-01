import CollimationCore
import Foundation

/// A mount that moves the simulated star, for the Simulator, demos and tests.
public actor SimulatedMount: MountController {
    public nonisolated let log: AsyncStream<MountLogEntry>
    private let logContinuation: AsyncStream<MountLogEntry>.Continuation

    /// Moves the star by an image offset at zoom 1 (e.g. `SyntheticFrameSource.moveStar`).
    private let moveStar: @Sendable (Point2) async -> Void
    /// Star motion (pixels/second at zoom 1) per axis at rate 1. Deliberately rotated and
    /// non-orthogonal, like a phone at an arbitrary angle behind a star diagonal.
    private let axisVectors: [MountAxis: Point2]
    private let pixelsPerArcsec: Double

    private var velocities: [MountAxis: Point2] = [:]
    private var ticker: Task<Void, Never>?
    private var connected = false
    private var logID = 0

    public init(
        pixelsPerArcsec: Double = 0.25,
        azimuthAngle: Double = 200 * .pi / 180,
        altitudeAngle: Double = 115 * .pi / 180,
        moveStar: @escaping @Sendable (Point2) async -> Void
    ) {
        self.moveStar = moveStar
        self.pixelsPerArcsec = pixelsPerArcsec
        axisVectors = [
            .azimuth: Point2(cos(azimuthAngle), sin(azimuthAngle)),
            .altitude: Point2(cos(altitudeAngle), sin(altitudeAngle)),
        ]
        (log, logContinuation) = AsyncStream.makeStream(of: MountLogEntry.self, bufferingPolicy: .bufferingNewest(500))
    }

    public func connect() async throws -> String {
        connected = true
        note("Simulated mount connected")
        ticker = Task { [weak self] in
            var last = ContinuousClock.now
            while !Task.isCancelled {
                try? await Task.sleep(for: .milliseconds(20))
                let now = ContinuousClock.now
                let dt = (now - last) / .seconds(1)
                last = now
                await self?.tick(dt)
            }
        }
        return "Simulated"
    }

    public func disconnect() async {
        connected = false
        velocities.removeAll()
        ticker?.cancel()
        ticker = nil
        note("Simulated mount disconnected")
    }

    public func move(_ axis: MountAxis, _ direction: MoveDirection, rate: Int) async throws {
        guard connected else { throw MountError.notConnected }
        let speed = SlewRate.speed(rate) * pixelsPerArcsec * Double(direction.rawValue)
        velocities[axis] = rate == 0 ? nil : axisVectors[axis]! * speed
        note("\(axis.shortName) \(rate == 0 ? "stop" : "\(direction == .positive ? "+" : "−") rate \(rate)")")
    }

    public func stop(_ axis: MountAxis) async throws {
        try await move(axis, .positive, rate: 0)
    }

    public func stopAll() async {
        velocities.removeAll()
        note("Stop all")
    }

    public func stopTracking() async throws {
        guard connected else { throw MountError.notConnected }
        note("Tracking off")
    }

    public func positions() async throws -> [MountAxis: Double] { [:] }

    private func tick(_ dt: Double) async {
        let v = velocities.values.reduce(Point2.zero, +)
        guard v != .zero else { return }
        await moveStar(v * dt)
    }

    private func note(_ text: String) {
        logID += 1
        logContinuation.yield(MountLogEntry(id: logID, kind: .info, text: text))
    }
}
