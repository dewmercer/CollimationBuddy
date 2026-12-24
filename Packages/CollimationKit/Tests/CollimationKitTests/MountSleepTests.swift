// Packages/CollimationKit/Tests/CollimationKitTests/MountSleepTests.swift
//
// Purpose:
//   Tests of what the mount coordinator does when the Mac goes to sleep and wakes up.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CelestronAUX
import CollimationCore
import Foundation
import Testing

/// Once the Mac sleeps nothing can stop a moving mount, so it is stopped first.
@MainActor
@Suite struct MountSleepTests {
    typealias Rig = MountAutomationTests.Rig

    /// Checks that the axes stay where they are, although time goes on.
    /// - Parameter rig: The mount and its coordinator.
    /// - Throws: When the positions can't be read.
    private func expectStill(_ rig: Rig) async throws {
        let before = try #require(await rig.coordinator.axisPositions())
        rig.clock.advance(60)
        #expect(try #require(await rig.coordinator.axisPositions()) == before, "the motors kept going")
    }

    /// A held arrow has stopped by the time the Mac may sleep.
    @Test func sleepStopsAnArrow() async throws {
        let rig = Rig()
        let c = rig.coordinator
        c.tuning.jogTimeout = 1e9
        let mount = GatedGotoMount(rig.mount)
        await c.connect(mount, simulated: true, stopTracking: false)
        c.jog(.left)
        try await rig.wait("the move") { mount.commands.contains("move") }
        await c.prepareForSleep()
        #expect(c.state.activity == .idle)
        #expect(c.state.message == "The Mac went to sleep, so the mount was stopped.")
        try await expectStill(rig)
        await c.disconnect()
    }

    /// A slew has stopped by the time the Mac may sleep, and Keep Centered is off.
    @Test func sleepStopsASlewAndKeepCentered() async throws {
        let rig = Rig()
        let c = rig.coordinator
        c.tuning.slewTimeout = 1e9
        await c.connect(rig.mount, simulated: true, stopTracking: false)
        try await rig.calibrate()
        c.setKeepCentered(true)
        await rig.mount.setGotoSpeed(10) // it will not arrive during the test
        c.slew(to: [.azimuth: 0.4, .altitude: 0.2], name: "Deneb")
        try await rig.wait("the slew to start") { c.state.activity == .slewing("Deneb") }
        await c.prepareForSleep()
        #expect(!c.isAutomating)
        #expect(!c.state.keepCentered)
        #expect(c.state.message == "The Mac went to sleep, so the mount was stopped and Keep Centered was turned off.")
        try await expectStill(rig)
        await c.disconnect()
    }

    /// The hand control may be slewing a mount that the app isn't moving, so that one gets no stop.
    @Test func sleepLeavesAStillMountAlone() async throws {
        let rig = Rig()
        let c = rig.coordinator
        let mount = GatedGotoMount(rig.mount)
        await c.connect(mount, simulated: true, stopTracking: false)
        await c.prepareForSleep()
        #expect(mount.commands.isEmpty)
        #expect(c.state.message == nil)
        await c.disconnect()
    }

    /// A camera frame or a remote can't start a movement between the stop and the sleep.
    @Test func nothingMovesTheMountUntilTheMacWakes() async throws {
        let rig = Rig()
        let c = rig.coordinator
        c.tuning.jogTimeout = 1e9
        let mount = GatedGotoMount(rig.mount)
        await c.connect(mount, simulated: true, stopTracking: false)
        try await rig.calibrate()
        await c.prepareForSleep()
        let before = mount.commands
        c.jog(.left)
        c.recenter()
        c.slew(to: [.azimuth: 0.4], name: "Deneb")
        #expect(!c.canRecenter)
        #expect(!c.isAutomating)
        #expect(c.state.activity == .idle)
        #expect(mount.commands == before)
        c.wake()
        #expect(c.canRecenter)
        c.jog(.left)
        try await rig.wait("the move") { mount.commands.count > before.count }
        #expect(mount.commands.last == "move")
        await c.disconnect()
    }

    /// A stop that the mount didn't confirm is not called done, and is sent again after waking.
    @Test func anUnconfirmedStopIsSentAgainAfterWaking() async throws {
        let rig = Rig()
        let c = rig.coordinator
        c.tuning.jogTimeout = 1e9
        let mount = GatedGotoMount(rig.mount)
        await c.connect(mount, simulated: true, stopTracking: false)
        c.jog(.left)
        try await rig.wait("the move") { mount.commands.contains("move") }
        mount.failStops(true)
        await c.prepareForSleep()
        #expect(c.state.message == MountCoordinator.leftMoving)
        mount.failStops(false)
        let stops = mount.commands.filter { $0 == "stop" }.count
        c.wake()
        try await rig.wait("the second stop") { c.state.message == "The mount was stopped." }
        #expect(mount.commands.filter { $0 == "stop" }.count == stops + 2)
        await c.disconnect()
    }
}
