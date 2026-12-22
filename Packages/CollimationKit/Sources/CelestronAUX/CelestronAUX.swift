// Packages/CollimationKit/Sources/CelestronAUX/CelestronAUX.swift
//
// Purpose:
//   What the app needs from a telescope mount (`MountController`), and the network defaults of
//   Celestron's SkyPortal module.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation

/// Celestron AUX-bus protocol over SkyPortal WiFi (Direct mode: 1.2.3.4:2000).
public enum CelestronAUX {
    /// The SkyPortal module's address on its own WiFi network.
    public static let defaultHost = "1.2.3.4"
    /// The module's TCP port.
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
    /// - Returns: A short description of the mount.
    /// - Throws: A `MountError` when the mount can't be reached or a motor doesn't answer.
    func connect() async throws -> String
    /// Closes the connection. Does nothing when there is none.
    func disconnect() async
    /// Starts moving an axis at a hand-control rate (1…9) until `stop`.
    /// - Parameters:
    ///   - axis: The axis to move.
    ///   - direction: Which way.
    ///   - rate: Hand-control rate. Valid range: 0 (stop) to 9.
    /// - Throws: A `MountError` when the mount doesn't confirm; it may be moving all the same.
    func move(_ axis: MountAxis, _ direction: MoveDirection, rate: Int) async throws
    /// Stops an axis.
    /// - Parameter axis: The axis to stop.
    /// - Throws: A `MountError` when the mount doesn't confirm.
    func stop(_ axis: MountAxis) async throws
    /// Best-effort stop of both axes; never throws.
    func stopAll() async
    /// Sets both axes' tracking (guide) rates to zero, for a fixed artificial star.
    /// - Throws: A `MountError` when the mount doesn't confirm.
    func stopTracking() async throws
    /// Axis positions as fractions of a turn (diagnostics).
    /// - Returns: The positions, 0 up to but not including 1. An axis that couldn't be read is left out.
    /// - Throws: A `MountError` when the mount doesn't answer.
    func positions() async throws -> [MountAxis: Double]
    /// Starts turning an axis at full speed to a position (a fraction of a turn); returns at once.
    /// - Parameters:
    ///   - axis: The axis to turn.
    ///   - position: The target as a fraction of a turn.
    /// - Throws: A `MountError` when the mount doesn't confirm.
    func goto(_ axis: MountAxis, position: Double) async throws
    /// True once the axis has finished its goto (or is not slewing).
    /// - Parameter axis: The axis to ask about.
    /// - Returns: Whether the axis has stopped slewing.
    /// - Throws: A `MountError` when the mount doesn't answer.
    func isSlewDone(_ axis: MountAxis) async throws -> Bool
    /// A cheap request that checks the mount still answers (not logged).
    /// - Throws: A `MountError` when the mount doesn't answer.
    func ping() async throws
}
