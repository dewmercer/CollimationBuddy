// CollimationBuddy/ContentView.swift
//
// Purpose:
//   The app's first screen: choosing whether the device is the scope camera or a remote, and showing
//   that role.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import CollimationUI
import SwiftUI

/// What this device does in a collimation session.
enum AppRole: String, CaseIterable, Identifiable {
    /// Attached to the eyepiece: runs the camera, analysis and mount control.
    case scopeCamera
    /// Shows the view from a scope camera and controls it remotely.
    case remote

    var id: String { rawValue }

    var title: String {
        switch self {
        case .scopeCamera: "Scope Camera"
        case .remote: "Remote Control"
        }
    }

    var summary: String {
        #if os(macOS)
        switch self {
        case .scopeCamera: "Connect a ZWO or USB camera to this Mac. It analyzes the star and drives the telescope."
        case .remote: "View and control the scope camera at the eyepiece from this Mac."
        }
        #else
        switch self {
        case .scopeCamera: "Mount this device on the eyepiece. It analyzes the star and drives the telescope."
        case .remote: "View and control the iPhone on the eyepiece from this device."
        }
        #endif
    }

    var systemImage: String {
        switch self {
        case .scopeCamera: "camera.viewfinder"
        case .remote: "ipad.and.iphone"
        }
    }

    /// iPhone defaults to the camera role, iPad and Mac to remote.
    @MainActor static var deviceDefault: AppRole {
        #if os(macOS)
        .remote
        #else
        UIDevice.current.userInterfaceIdiom == .phone ? .scopeCamera : .remote
        #endif
    }

    /// The roles this device may take. Only an iPhone or a Mac can be the scope camera; an iPad
    /// is always a remote. UI tests (launched with `-uiTestReset`) may still run an iPad as a
    /// simulated scope camera, to check the iPad layouts of the session screen.
    /// - Returns: at least one role, the device default first.
    @MainActor static var available: [AppRole] {
        #if os(iOS)
        if UIDevice.current.userInterfaceIdiom != .phone,
           !ProcessInfo.processInfo.arguments.contains("-uiTestReset") {
            return [.remote]
        }
        #endif
        let first = deviceDefault
        return [first] + allCases.filter { $0 != first }
    }

    /// The role given as a launch argument (`-appRole scopeCamera`), as the UI tests do. A role
    /// saved by an older version of the app is not looked at.
    /// - Returns: the role, or nil when there is no such argument or it names no role.
    static var fromLaunchArguments: AppRole? {
        let arguments = UserDefaults.standard.volatileDomain(forName: UserDefaults.argumentDomain)
        return (arguments["appRole"] as? String).flatMap(AppRole.init(rawValue:))
    }
}

struct ContentView: View {
    /// The role chosen since the app started, or nil when none is. It is kept only while the app
    /// runs, so that every start asks again.
    @Binding var chosenRole: AppRole?
    /// The mode this device last used as the scope camera, for the colors of the role choice.
    @AppStorage(LocalSession.observingModeKey) private var savedMode: ObservingMode = .day

    /// The chosen role if this device may take it; else the only role it may take (an iPad is
    /// always a remote), or nil to ask.
    private var role: AppRole? {
        let available = AppRole.available
        if let chosenRole, available.contains(chosenRole) { return chosenRole }
        return available.count == 1 ? available[0] : nil
    }

    /// Whether the user can switch roles (not on an iPad, which is always a remote).
    private var canChangeRole: Bool { AppRole.available.count > 1 }

    var body: some View {
        if let role {
            NavigationStack {
                Group {
                    switch role {
                    case .scopeCamera: ScopeCameraView()
                    case .remote: RemoteRootView()
                    }
                }
                .environment(\.changeRole, canChangeRole ? ChangeRoleAction { chosenRole = nil } : nil)
                .toolbar {
                    // Shown until a session starts; the session screen has it in Settings.
                    if canChangeRole {
                        ToolbarItem(placement: Self.changeRolePlacement) {
                            Button("Change Role", systemImage: "arrow.left.arrow.right") { chosenRole = nil }
                        }
                    }
                }
            }
        } else {
            // A stack of its own, so that the night colors also cover its title but no session,
            // which has its own.
            NavigationStack {
                RoleSelectionView(isNight: savedMode == .night) { chosenRole = $0 }
            }
            .nightColors(savedMode == .night)
        }
    }
}

extension ContentView {
    /// Where the Change Role button goes.
    fileprivate static var changeRolePlacement: ToolbarItemPlacement {
        #if os(macOS)
        .navigation
        #else
        .topBarLeading
        #endif
    }
}

struct RoleSelectionView: View {
    /// Whether the screen is shown in the red night colors, which need brighter small text.
    var isNight = false
    /// Called with the role the user taps.
    var onSelect: (AppRole) -> Void

    var body: some View {
        List {
            Section {
                ForEach(orderedRoles) { role in
                    Button { onSelect(role) } label: {
                        Label {
                            VStack(alignment: .leading, spacing: 4) {
                                Text(role.title).font(.headline)
                                Text(role.summary).font(.subheadline)
                                    .foregroundStyle(isNight ? AnyShapeStyle(Color.secondaryText) : AnyShapeStyle(.secondary))
                            }
                        } icon: {
                            Image(systemName: role.systemImage)
                        }
                        .padding(.vertical, 4)
                    }
                    .tint(.primary)
                }
            } header: {
                Text("Use this device as")
            }
            Section { AboutButton() }
        }
        .navigationTitle("Collimation Buddy")
    }

    /// The roles this device may take, its default first.
    private var orderedRoles: [AppRole] { AppRole.available }
}

#Preview("Role selection") {
    NavigationStack { RoleSelectionView { _ in } }
}
