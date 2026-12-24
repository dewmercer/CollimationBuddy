// CollimationBuddy/Session/ScopeCameraView.swift
//
// Purpose:
//   The scope camera's screen: its session, with the PIN when a remote wants to pair.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationUI
import RemoteLink
import SwiftUI

/// The scope-camera role: live analysis of the star seen through the eyepiece.
struct ScopeCameraView: View {
    @State private var session = LocalSession()
    /// On the Mac the camera keeps running while the window exists, even hidden or in the
    /// background, so a remote can keep using it.
    #if os(iOS)
    @Environment(\.scenePhase) private var scenePhase
    #endif

    var body: some View {
        SessionView(surface: session)
            .overlay {
                // All of them: showing only the first would let a stranger's request hide yours.
                if !session.pairingRequests.isEmpty {
                    ScrollView {
                        ForEach(session.pairingRequests) { PairingPINCard(request: $0) }
                    }
                    .scrollBounceBehavior(.basedOnSize)
                    .defaultScrollAnchor(.center)
                }
            }
            .animation(.default, value: session.pairingRequests)
            .environment(\.imageOrientation, ImageOrientationOption(
                orientation: session.imageOrientation,
                rotate: { [session] in session.rotateImage() },
                setFlipHorizontal: { [session] in session.setFlipHorizontal($0) },
                setFlipVertical: { [session] in session.setFlipVertical($0) }
            ))
            .environment(\.remoteHostOptions, RemoteHostOptions(
                pairedCount: session.pairedRemoteCount,
                forgetPaired: { [session] in session.forgetPairedRemotes() },
                allowsBluetooth: session.allowsBluetoothRemotes,
                setAllowsBluetooth: { [session] in session.setAllowsBluetoothRemotes($0) },
                bluetoothProblem: session.bluetoothProblem
            ))
            #if os(macOS)
            .environment(\.installedCameraSoftwareKey, InstalledLibrary.allowedKey)
            .onSystemSleep({ [session] in await session.prepareForSleep() }, didWake: { [session] in session.wake() })
            #endif
            .keepsDisplayAwake()
            .onAppear { session.activate() }
            .onDisappear { session.deactivate() }
            #if os(iOS)
            .onChange(of: scenePhase) { _, phase in
                if phase == .active { session.activate() } else if phase == .background { session.deactivate() }
            }
            #endif
    }
}

/// Shown on the scope camera while a new remote pairs: the PIN to type into the remote.
private struct PairingPINCard: View {
    let request: PairingRequest

    var body: some View {
        VStack(spacing: 12) {
            Label("Pairing Request", systemImage: "lock.iphone").font(.headline)
            Text("Enter this PIN on \(request.deviceName):")
                .multilineTextAlignment(.center)
                .foregroundStyle(.secondary)
            Text(spaced(request.pin))
                .font(.system(size: 44, weight: .bold, design: .monospaced))
                .accessibilityLabel(request.pin.map(String.init).joined(separator: " "))
        }
        .padding(24)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 20))
        .padding()
        .transition(.scale.combined(with: .opacity))
    }

    /// "123456" → "123 456"
    /// - Parameter pin: The digits.
    /// - Returns: The digits with a space in the middle.
    private func spaced(_ pin: String) -> String {
        let mid = pin.index(pin.startIndex, offsetBy: pin.count / 2)
        return pin[..<mid] + " " + pin[mid...]
    }
}
