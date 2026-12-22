// CollimationBuddy/Session/LocalSession+Stars.swift
//
// Purpose:
//   The star guide of the scope camera's session: suggesting stars, syncing on one and turning the
//   telescope to one, and finding the device's location.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CelestronAUX
import CollimationCore
import CoreLocation
import Foundation

/// The star guide on the scope camera: suggests stars to collimate on from this iPhone's location
/// and the time, and slews to them once the motors have been synced on a star.
extension LocalSession {
    private enum StarKeys {
        /// The lowest altitude to suggest.
        static let minAltitude = "starMinAltitude"
        /// The highest altitude to suggest.
        static let maxAltitude = "starMaxAltitude"
        /// Latitude of the last location.
        static let latitude = "skyLatitude"
        /// Longitude of the last location.
        static let longitude = "skyLongitude"
    }

    /// Suggestions move with the sky; this often is plenty for choosing a star.
    private static let starRefresh: Duration = .seconds(30)

    /// Loads the saved altitudes and location, and lists the stars.
    func setUpStarGuide() {
        let d = UserDefaults.standard
        if let lo = d.object(forKey: StarKeys.minAltitude) as? Double,
           let hi = d.object(forKey: StarKeys.maxAltitude) as? Double, lo < hi {
            starGuide.minAltitude = lo
            starGuide.maxAltitude = hi
        }
        if let lat = d.object(forKey: StarKeys.latitude) as? Double, let lon = d.object(forKey: StarKeys.longitude) as? Double {
            starGuide.location = GeoLocation(latitude: lat, longitude: lon)
        }
        starTask = Task { [weak self] in
            while !Task.isCancelled {
                self?.refreshStars()
                try? await Task.sleep(for: Self.starRefresh)
            }
        }
    }

    /// Lists the stars for the present time and place.
    func refreshStars() {
        guard let location = starGuide.location else {
            starGuide.suggestions = []
            starGuide.sunAltitude = nil
            return
        }
        let now = Date()
        starGuide.sunAltitude = SkyMath.sunPosition(at: now, from: location).altitude
        starGuide.suggestions = StarFinder.suggestions(at: now, from: location, minAltitude: starGuide.minAltitude,
                                                      maxAltitude: starGuide.maxAltitude)
    }

    // MARK: ControlSurface

    /// Sets between which altitudes stars are suggested. Does nothing when the lowest isn't below the
    /// highest.
    /// - Parameters:
    ///   - min: The lowest altitude in degrees; limited to 0 to 85.
    ///   - max: The highest altitude in degrees; limited to 5 to 90.
    func setStarAltitudes(min: Double, max: Double) {
        let lo = min.clamped(to: 0...85), hi = max.clamped(to: 5...90)
        guard lo < hi else { return }
        starGuide.minAltitude = lo
        starGuide.maxAltitude = hi
        UserDefaults.standard.set(lo, forKey: StarKeys.minAltitude)
        UserDefaults.standard.set(hi, forKey: StarKeys.maxAltitude)
        refreshStars()
    }

    /// Asks the system for the device's location.
    func updateLocation() {
        if locator == nil {
            let l = Locator()
            l.onUpdate = { [weak self] location, problem in self?.locationUpdated(location, problem: problem) }
            locator = l
        }
        locator?.request()
    }

    /// Takes over a new location, or shows why there is none.
    /// - Parameters:
    ///   - location: The location, or nil.
    ///   - problem: Why it couldn't be found, or nil.
    private func locationUpdated(_ location: GeoLocation?, problem: String?) {
        starGuide.locationProblem = problem
        guard let location else { return }
        starGuide.location = location
        UserDefaults.standard.set(location.latitude, forKey: StarKeys.latitude)
        UserDefaults.standard.set(location.longitude, forKey: StarKeys.longitude)
        refreshStars()
    }

    /// The named star is in the camera's view: ties the motor positions to where it is now.
    /// - Parameter name: The star's name, as in the catalogue.
    func syncOnStar(_ name: String) {
        guard mount.connection.isConnected else { return tell("Connect to the mount first.") }
        guard let location = starGuide.location else { return tell("The star positions need this iPhone's location.") }
        let coordinator = self.coordinator!
        let epoch = syncEpoch
        Task {
            let axes = await coordinator.axisPositions()
            // The syncs were forgotten (connection lost or reset) while reading: this reading is stale.
            guard epoch == syncEpoch else { return }
            guard let axes, let az = axes[.azimuth], let alt = axes[.altitude] else {
                return tell("Could not read the mount's position. Try again.")
            }
            guard let sky = StarFinder.position(of: name, at: Date(), from: location) else { return }
            pointing.add(SyncPoint(name: name, sky: sky, azimuthAxis: az * 360, altitudeAxis: alt * 360))
            showSyncs()
            tell(pointing.directionsConfirmed || pointing.syncs.count > 1
                 ? "Synced on \(name)."
                 : "Synced on \(name). Slews to stars nearby should land close; sync on a second star in another part of the sky to make the rest reliable.")
        }
    }

    /// Turns the telescope to a star and centers it. It needs a connected, synced mount and a location.
    /// - Parameter name: The star's name, as in the catalogue.
    func slewToStar(_ name: String) {
        guard mount.connection.isConnected else { return tell("Connect to the mount first.") }
        guard let location = starGuide.location else { return tell("The star positions need this iPhone's location.") }
        guard pointing.isUsable else {
            return tell("Sync first: centre one of these stars (the hand control's GOTO is quickest), then tap Sync on it.")
        }
        // A real telescope never swings around in daylight: it could point near the Sun.
        if !mount.isSimulated, starGuide.sunIsUp {
            return tell("Slewing is off until the Sun is well below the horizon.")
        }
        guard let sky = StarFinder.position(of: name, at: Date(), from: location) else { return }
        guard sky.altitude >= starGuide.minAltitude, sky.altitude <= starGuide.maxAltitude else {
            return tell(String(format: "%@ is at %.0f°, outside your altitude limits.", name, sky.altitude))
        }
        guard let axes = pointing.axisPositions(for: sky) else { return }
        starGuide.message = nil
        coordinator.slew(to: [.azimuth: axes.azimuth, .altitude: axes.altitude], name: name)
    }

    /// Forgets the synced stars and clears the message.
    func clearStarSyncs() {
        forgetStarSyncs()
        tell(nil)
    }

    /// Forgets the synced stars; a sync still under way no longer counts.
    func forgetStarSyncs() {
        syncEpoch += 1
        pointing.clear()
        showSyncs()
    }

    /// Shows the synced stars and what the model found out.
    private func showSyncs() {
        starGuide.syncedStars = pointing.syncs.map(\.name)
        starGuide.directionsConfirmed = pointing.directionsConfirmed
        starGuide.modelProblem = pointing.problem
    }

    /// Shows a message in the star guide.
    /// - Parameter message: The message, or nil for none.
    private func tell(_ message: String?) {
        starGuide.message = message
    }
}

/// One-off location fixes for the star positions (city-level accuracy is plenty).
@MainActor
final class Locator: NSObject, CLLocationManagerDelegate {
    var onUpdate: ((GeoLocation?, String?) -> Void)?
    private let manager = CLLocationManager()

    /// A locator that hasn't asked yet.
    override init() {
        super.init()
        manager.delegate = self
        manager.desiredAccuracy = kCLLocationAccuracyKilometer
    }

    /// Asks for the location once, asking for permission first when needed.
    func request() {
        switch manager.authorizationStatus {
        case .notDetermined: manager.requestWhenInUseAuthorization() // then `didChangeAuthorization`
        case .denied, .restricted: onUpdate?(nil, Self.deniedMessage)
        default: manager.requestLocation()
        }
    }

    /// Shown when the user has refused access to the location.
    static let deniedMessage = "Location access is off for Collimation Buddy. Turn it on in Settings › Privacy & Security › Location Services, so the app knows which stars are up."

    /// The user allowed or refused access to the location.
    /// - Parameter manager: The system's location manager.
    nonisolated func locationManagerDidChangeAuthorization(_ manager: CLLocationManager) {
        let status = manager.authorizationStatus
        Task { @MainActor in
            switch status {
            case .authorizedWhenInUse, .authorizedAlways: self.manager.requestLocation()
            case .denied, .restricted: self.onUpdate?(nil, Self.deniedMessage)
            default: break
            }
        }
    }

    /// The location was found.
    /// - Parameters:
    ///   - manager: The system's location manager.
    ///   - locations: The locations, newest last.
    nonisolated func locationManager(_ manager: CLLocationManager, didUpdateLocations locations: [CLLocation]) {
        guard let c = locations.last?.coordinate else { return }
        let location = GeoLocation(latitude: c.latitude, longitude: c.longitude)
        Task { @MainActor in self.onUpdate?(location, nil) }
    }

    /// The location couldn't be found.
    /// - Parameters:
    ///   - manager: The system's location manager.
    ///   - error: Why.
    nonisolated func locationManager(_ manager: CLLocationManager, didFailWithError error: Error) {
        let message = "Could not find this iPhone's location: \(error.localizedDescription)"
        Task { @MainActor in self.onUpdate?(nil, message) }
    }
}
