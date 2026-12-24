// Packages/CollimationKit/Tests/CollimationKitTests/ObservingModeTests.swift
//
// Purpose:
//   Tests what the day/night button switches to and how it is named.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Testing

/// Switching between night and day mode.
struct ObservingModeTests {
    /// The button switches to the other mode and says which one that is.
    @Test func switchesToTheOtherMode() {
        #expect(ObservingMode.night.other == .day)
        #expect(ObservingMode.day.other == .night)
        #expect(ObservingMode.night.switchTitle == "Switch to Day")
        #expect(ObservingMode.day.switchTitle == "Switch to Night")
    }
}
