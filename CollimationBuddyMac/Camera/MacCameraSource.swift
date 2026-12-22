// CollimationBuddyMac/Camera/MacCameraSource.swift
//
// Purpose:
//   The Mac's scope camera: a ZWO ASI camera when one is plugged in, then a Player One,
//   ToupTek or QHYCCD camera (the last two only when the user installed the maker's
//   SDK), otherwise the first USB (UVC) camera. The choice is made on every
//   start, so plugging in any of them while the app waits for a camera picks it up on the
//   next retry.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation
import Synchronization

/// Chooses between the ZWO, Player One, ToupTek, QHY and USB camera sources on each start and forwards
/// to the one running. `LocalSession` never overlaps `start`, `apply` and `stop` calls on a source.
final class MacCameraSource: FrameSource, CameraErrorReporting, @unchecked Sendable {
    private let zwo = ZWOFrameSource(driver: ASICameraDriver())
    private let playerOne = ZWOFrameSource(driver: PlayerOneCameraDriver())
    private let toupTek = ZWOFrameSource(driver: ToupTekCameraDriver())
    private let qhy = ZWOFrameSource(driver: QHYCameraDriver())
    private let video = VideoCaptureSource()
    /// The source started last, or nil before any start.
    private let active = Mutex<(any FrameSource & CameraErrorReporting)?>(nil)

    /// Starts the first camera found: an astronomy camera, or else a USB video camera.
    /// - Parameter settings: The settings to start with.
    /// - Returns: The frames, and the capabilities and settings in use.
    /// - Throws: An error when there is no camera or it can't be started.
    func start(settings: CameraSettings) async throws -> FrameStreamStart {
        await stop()
        let source: any FrameSource & CameraErrorReporting
        if ASIGetNumOfConnectedCameras() > 0 {
            source = zwo
        } else if PlayerOneCameraDriver.connectedCount > 0 {
            source = playerOne
        } else if ToupTekSDK.connectedCount > 0 {
            source = toupTek
        } else if QHYSDK.connectedCount > 0 {
            source = qhy
        } else if VideoCaptureSource.firstUSBDevice() != nil {
            source = video
        } else {
            throw ZWOCameraError.noCamera
        }
        active.withLock { $0 = source }
        return try await source.start(settings: settings)
    }

    /// Changes the running camera's settings.
    /// - Parameter settings: The settings.
    /// - Returns: The settings in use and what the camera can do.
    /// - Throws: `ZWOCameraError.noCamera` when no camera is running; an error of the camera when it
    ///   refuses them.
    func apply(_ settings: CameraSettings) async throws -> (CameraSettings, CameraCapabilities) {
        guard let source = active.withLock({ $0 }) else { throw ZWOCameraError.noCamera }
        return try await source.apply(settings)
    }

    /// Stops the running camera, if any.
    func stop() async {
        await active.withLock({ $0 })?.stop()
    }

    var lastError: (any Error)? { active.withLock { $0 }?.lastError }
}
