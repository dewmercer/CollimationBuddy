// Packages/CollimationKit/Sources/CollimationUI/SettingsPanel.swift
//
// Purpose:
//   The settings, with the actions that only some devices offer.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import SwiftUI

/// Leaves the session and returns to the role choice (set by the app).
public struct ChangeRoleAction: Equatable {
    let action: @MainActor () -> Void

    /// An action for a button.
    /// - Parameter action: What to do.
    public init(_ action: @escaping @MainActor () -> Void) { self.action = action }

    /// Does the action.
    @MainActor func callAsFunction() { action() }

    /// The app sets one action for its lifetime; comparing as equal avoids needless redraws.
    /// - Parameters:
    ///   - lhs: One value.
    ///   - rhs: The other value.
    /// - Returns: Always true.
    public static func == (lhs: Self, rhs: Self) -> Bool { true }
}

/// Scope camera only: how remotes may connect to this iPhone.
public struct RemoteHostOptions: Equatable {
    let pairedCount: Int
    let forgetPaired: @MainActor () -> Void
    let allowsBluetooth: Bool
    let setAllowsBluetooth: @MainActor (Bool) -> Void
    /// Why Bluetooth remotes cannot connect, or nil.
    let bluetoothProblem: String?

    /// What the settings show about remotes on the scope camera.
    /// - Parameters:
    ///   - pairedCount: How many devices are paired. Valid range: 0 or more.
    ///   - forgetPaired: Forgets them all.
    ///   - allowsBluetooth: Whether remotes may connect over Bluetooth.
    ///   - setAllowsBluetooth: Changes that.
    ///   - bluetoothProblem: Why Bluetooth can't be used, or nil.
    public init(pairedCount: Int, forgetPaired: @escaping @MainActor () -> Void,
                allowsBluetooth: Bool, setAllowsBluetooth: @escaping @MainActor (Bool) -> Void,
                bluetoothProblem: String?) {
        self.pairedCount = pairedCount
        self.forgetPaired = forgetPaired
        self.allowsBluetooth = allowsBluetooth
        self.setAllowsBluetooth = setAllowsBluetooth
        self.bluetoothProblem = bluetoothProblem
    }

    /// Compares what is shown; the actions don't count.
    /// - Parameters:
    ///   - lhs: One value.
    ///   - rhs: The other value.
    /// - Returns: Whether both show the same.
    public static func == (lhs: Self, rhs: Self) -> Bool {
        lhs.pairedCount == rhs.pairedCount && lhs.allowsBluetooth == rhs.allowsBluetooth
            && lhs.bluetoothProblem == rhs.bluetoothProblem
    }
}

/// Scope camera only: turning the camera image in 90° steps and mirroring it.
public struct ImageOrientationOption: Equatable {
    let orientation: ImageOrientation
    let rotate: @MainActor () -> Void
    let setFlipHorizontal: @MainActor (Bool) -> Void
    let setFlipVertical: @MainActor (Bool) -> Void

    /// What the settings show about the image's orientation.
    /// - Parameters:
    ///   - orientation: The orientation now.
    ///   - rotate: Turns the image a quarter further.
    ///   - setFlipHorizontal: Turns mirroring left to right on or off.
    ///   - setFlipVertical: Turns mirroring top to bottom on or off.
    public init(orientation: ImageOrientation, rotate: @escaping @MainActor () -> Void,
                setFlipHorizontal: @escaping @MainActor (Bool) -> Void,
                setFlipVertical: @escaping @MainActor (Bool) -> Void) {
        self.orientation = orientation
        self.rotate = rotate
        self.setFlipHorizontal = setFlipHorizontal
        self.setFlipVertical = setFlipVertical
    }

    /// Compares what is shown; the actions don't count.
    /// - Parameters:
    ///   - lhs: One value.
    ///   - rhs: The other value.
    /// - Returns: Whether both show the same.
    public static func == (lhs: Self, rhs: Self) -> Bool { lhs.orientation == rhs.orientation }
}

extension EnvironmentValues {
    @Entry public var changeRole: ChangeRoleAction?
    @Entry public var remoteHostOptions: RemoteHostOptions?
    @Entry public var imageOrientation: ImageOrientationOption?
    /// Mac scope camera only: the UserDefaults key of the choice to load camera makers' software
    /// installed on the Mac.
    @Entry public var installedCameraSoftwareKey: String?
}

/// The choice to load ToupTek's or QHYCCD's software on the Mac.
private struct InstalledCameraSoftwareSection: View {
    @AppStorage private var isOn: Bool

    /// - Parameter key: The UserDefaults key the choice is saved under.
    init(key: String) { _isOn = AppStorage(wrappedValue: false, key) }

    var body: some View {
        Section {
            Toggle(isOn: $isOn) {
                Label("Use Installed Camera Software", systemImage: "externaldrive.badge.plus")
            }
        } footer: {
            Text("Only for ToupTek and QHYCCD cameras: loads the maker's software from /usr/local/lib or /opt/homebrew/lib. It runs as part of Collimation Buddy, so turn this on only if you installed it yourself.")
                .foregroundStyle(.secondaryText)
        }
    }
}

/// The buttons that calibrate the screws and clear their calibration. A view of its own because the guidance
/// changes with every camera frame once the screws are calibrated: when that redrew the whole form, a tap in
/// the profile menu could be lost.
private struct ScrewCalibrationRows<S: ControlSurface>: View {
    let surface: S
    /// Closes the settings.
    let close: () -> Void

    var body: some View {
        Button {
            close()
            surface.startScrewCalibration()
        } label: {
            Label(surface.guidance.isCalibrated ? "Recalibrate Screws" : "Calibrate Screws", systemImage: "scope")
        }
        if surface.guidance.isCalibrated {
            Button(role: .destructive) {
                surface.clearScrewCalibration()
            } label: {
                Label("Clear Screw Calibration", systemImage: "trash")
            }
        }
    }
}

/// The switch that records frames, and how many are saved. A view of its own for the same reason as
/// `ScrewCalibrationRows`: the count goes up with the frames.
private struct RecordingRows<S: ControlSurface>: View {
    let surface: S

    var body: some View {
        Toggle(isOn: Binding(get: { surface.recordedFrames != nil }, set: { surface.setRecording($0) })) {
            Label("Record Frames", systemImage: "record.circle")
        }
        if let n = surface.recordedFrames {
            LabeledContent("Saved", value: "\(n) of \(FrameRecorder.maxFrames) frames")
        }
    }
}

/// Session settings. A sheet rather than a system menu so night mode can tint it red.
struct SettingsPanel<S: ControlSurface>: View {
    let surface: S
    /// Lets the user show where the screws are on the picture.
    let placeScrews: () -> Void
    /// Remote only.
    var onDisconnect: (() -> Void)?
    /// In the wide-layout sidebar rather than a sheet: nothing to dismiss, and help opens in a sheet
    /// (the sidebar has no navigation stack of its own).
    var isEmbedded = false
    @Environment(\.dismiss) private var dismiss
    @Environment(\.isNightMode) private var night
    @State private var showHelp = false
    /// A viewing preference of this device, not of the session.
    @AppStorage("showStarInset") private var showStarInset = true
    /// Also a preference of this device: speak on the one the user can hear.
    @AppStorage(SpeechSettings.key) private var speakInstructions = false
    @AppStorage(VoiceCommandSettings.key) private var listenForDone = false
    @State private var voicePermissionDenied = false
    @Environment(\.changeRole) private var changeRole
    @Environment(\.remoteHostOptions) private var remoteHost
    @Environment(\.imageOrientation) private var imageOrientation
    @Environment(\.installedCameraSoftwareKey) private var installedCameraSoftwareKey
    @State private var confirmForget = false
    @State private var naming = false
    @State private var newProfileName = ""
    @State private var confirmDeleteProfile = false
    @State private var showHistory = false

    private var activeProfileName: String {
        surface.profiles.first { $0.id == surface.activeProfileID }?.name ?? ""
    }

    private var newProfileNameIsUsable: Bool {
        let name = newProfileName.trimmingCharacters(in: .whitespacesAndNewlines)
        return !name.isEmpty && !surface.profiles.contains { $0.name.caseInsensitiveCompare(name) == .orderedSame }
    }

    private var historyView: some View {
        HistoryView(surface: surface, profileID: surface.activeProfileID ?? surface.profiles.first?.id ?? UUID(),
                    profileName: activeProfileName)
    }

    @ViewBuilder private var profileSection: some View {
        if !surface.profiles.isEmpty {
            Section {
                Picker(selection: Binding(get: { surface.activeProfileID ?? surface.profiles[0].id },
                                          set: { surface.selectProfile($0) })) {
                    ForEach(surface.profiles) { Text($0.name).tag($0.id) }
                } label: {
                    Label("Profile", systemImage: "binoculars")
                }
                if isEmbedded {
                    Button {
                        showHistory = true
                    } label: {
                        Label("History", systemImage: "clock.arrow.circlepath")
                    }
                } else {
                    NavigationLink {
                        historyView
                    } label: {
                        Label("History", systemImage: "clock.arrow.circlepath")
                    }
                }
                Button {
                    newProfileName = ""
                    naming = true
                } label: {
                    Label("New Profile\u{2026}", systemImage: "plus")
                }
                if surface.profiles.count > 1 {
                    Button(role: .destructive) {
                        confirmDeleteProfile = true
                    } label: {
                        Label("Delete \u{201C}\(activeProfileName)\u{201D}\u{2026}", systemImage: "trash")
                    }
                }
            } header: {
                Text("Telescope")
            } footer: {
                Text("Calibrations, image orientation, camera and mount calibration are saved separately for each profile.")
                    .foregroundStyle(.secondaryText)
            }
            .alert("New Profile", isPresented: $naming) {
                TextField("Name", text: $newProfileName)
                Button("Cancel", role: .cancel) {}
                Button("Create") { surface.createProfile(named: newProfileName) }
                    .disabled(!newProfileNameIsUsable)
            } message: {
                Text("Name the telescope. The new profile starts uncalibrated.")
            }
            .confirmationDialog("Delete \u{201C}\(activeProfileName)\u{201D}?", isPresented: $confirmDeleteProfile,
                                titleVisibility: .visible) {
                Button("Delete", role: .destructive) {
                    if let id = surface.activeProfileID { surface.deleteProfile(id) }
                }
            } message: {
                Text("Its calibrations and history will be lost.")
            }
        }
    }

    var body: some View {
        Form {
            profileSection

            Section {
                Picker("Observing", selection: Binding(get: { surface.observingMode }, set: { surface.setObservingMode($0) })) {
                    ForEach(ObservingMode.allCases) { mode in
                        Label(mode == .night ? "Night" : "Day", systemImage: mode.systemImage).tag(mode)
                    }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
            } header: {
                Text("Observing")
            } footer: {
                Text(surface.observingMode.summary).foregroundStyle(.secondaryText)
            }

            Section {
                Picker("Tolerance", selection: Binding(get: { surface.tolerance }, set: { surface.setTolerance($0) })) {
                    ForEach(CollimationTolerance.allCases) { Text($0.title).tag($0) }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                ScrewCalibrationRows(surface: surface, close: close)
                Button {
                    close()
                    placeScrews()
                } label: {
                    Label("Mark Screws on the Picture", systemImage: "circle.hexagongrid")
                }
                Toggle(isOn: Binding(get: { surface.soundCues }, set: { surface.setSoundCues($0) })) {
                    Label("Sound When Collimated", systemImage: "speaker.wave.2")
                }
            } header: {
                Text("Collimation (\(surface.analysisMode == .coarse ? "Coarse" : "Fine"))")
            } footer: {
                Text(toleranceText).foregroundStyle(.secondaryText)
            }

            Section {
                Toggle(isOn: Binding(get: { surface.compensatesBacklash }, set: { surface.setCompensatesBacklash($0) })) {
                    Label("Compensate for Backlash", systemImage: "gearshape.2")
                }
            } header: {
                Text("Mount")
            } footer: {
                Text("Backlash is slack in the mount's gears: after a change of direction, the motor turns a little before the telescope follows. With this on, Calibrate Mount measures it, and the app's own moves make up for it. Calibrate the mount again after turning this on. The arrows are not changed.")
                    .foregroundStyle(.secondaryText)
            }

            Section {
                Toggle(isOn: $speakInstructions) {
                    Label("Speak Instructions", systemImage: "speaker.wave.2.bubble")
                }
                Toggle(isOn: Binding(get: { listenForDone }, set: { setListenForDone($0) })) {
                    Label("Say \u{201C}Done\u{201D}", systemImage: "mic")
                }
            } header: {
                Text("Voice")
            } footer: {
                VStack(alignment: .leading, spacing: 6) {
                    Text("Speak Instructions says each screw instruction aloud on this device, so you can listen from the front of the telescope; AirPods work too. Turn it on only on the device you want to hear. It speaks even when the device is set to silent.")
                    Text("Say \u{201C}Done\u{201D} listens while a calibration step waits for you to turn a screw, so you can say \u{201C}done\u{201D} instead of tapping Done. Speech is recognized on this device if it can do that, and by Apple if it can\u{2019}t.")
                    if voicePermissionDenied {
                        Text("Collimation Buddy needs the microphone and speech recognition. Allow them in Settings › Privacy & Security, then turn this on again.")
                            .foregroundStyle(.orange)
                    }
                }
                .foregroundStyle(.secondaryText)
            }

            Section {
                RecordingRows(surface: surface)
            } header: {
                Text("Recording")
            } footer: {
                Text("Saves what the camera sees, about 3 frames a second, on the scope camera: on an iPhone in Files › On My iPhone › Collimation Buddy › Recordings, on a Mac in ~/Library/Containers/org.davemercer.CollimationBuddy/Data/Documents/Recordings. A minute of a real star in Coarse and in Fine mode helps tune when the app says \"Collimated\".")
                    .foregroundStyle(.secondaryText)
            }

            if let remoteHost {
                Section {
                    Toggle(isOn: Binding(get: { remoteHost.allowsBluetooth }, set: { remoteHost.setAllowsBluetooth($0) })) {
                        Label("Allow Bluetooth Remotes", systemImage: "dot.radiowaves.left.and.right")
                    }
                    if remoteHost.allowsBluetooth, let problem = remoteHost.bluetoothProblem {
                        Label(problem, systemImage: "exclamationmark.triangle").foregroundStyle(.orange)
                    }
                    LabeledContent("Paired Devices", value: "\(remoteHost.pairedCount)")
                    Button(role: .destructive) {
                        confirmForget = true
                    } label: {
                        Label("Forget Paired Devices", systemImage: "lock.rotation")
                    }
                    .disabled(remoteHost.pairedCount == 0)
                    .confirmationDialog("Forget all paired devices?", isPresented: $confirmForget, titleVisibility: .visible) {
                        Button("Forget Paired Devices", role: .destructive) { remoteHost.forgetPaired() }
                    } message: {
                        Text("Connected remotes will be disconnected and must enter a new PIN to connect again.")
                    }
                } header: {
                    Text("Remote Control")
                } footer: {
                    Text(Self.remoteControlFooter)
                        .foregroundStyle(.secondaryText)
                }
            }

            Section {
                if let imageOrientation {
                    Button {
                        imageOrientation.rotate()
                    } label: {
                        LabeledContent {
                            Text(imageOrientation.orientation.rotation.title).monospacedDigit()
                        } label: {
                            Label("Rotate Image 90°", systemImage: "rotate.right")
                        }
                    }
                    Toggle(isOn: Binding(get: { imageOrientation.orientation.flipHorizontal },
                                         set: { imageOrientation.setFlipHorizontal($0) })) {
                        Label("Flip Left to Right", systemImage: "arrow.left.and.right.righttriangle.left.righttriangle.right")
                    }
                    Toggle(isOn: Binding(get: { imageOrientation.orientation.flipVertical },
                                         set: { imageOrientation.setFlipVertical($0) })) {
                        Label("Flip Top to Bottom", systemImage: "arrow.up.and.down.righttriangle.up.righttriangle.down")
                    }
                }
                Toggle(isOn: $showStarInset) {
                    Label("Zoomed Star", systemImage: "plus.magnifyingglass")
                }
            } header: {
                Text("Display")
            } footer: {
                Text(imageOrientation == nil
                     ? "Zoomed Star shows an enlarged view of the star in the corner of the image, on this device."
                     : "Rotate and flip the camera image to match what you see at the eyepiece (a star diagonal mirrors it). Applies here and on remotes; calibrations follow. Zoomed Star shows an enlarged view of the star in the corner of the image, on this device.")
                    .foregroundStyle(.secondaryText)
            }

            if let installedCameraSoftwareKey {
                InstalledCameraSoftwareSection(key: installedCameraSoftwareKey)
            }

            Section {
                Toggle(isOn: Binding(get: { surface.usesSimulatedStar }, set: { surface.setUsesSimulatedStar($0) })) {
                    Label("Simulated Star", systemImage: "sparkles")
                }
            } footer: {
                Text("A computer-generated star with adjustable \"screws\" and a simulated mount, for trying the app indoors.")
                    .foregroundStyle(.secondaryText)
            }

            Section {
                if isEmbedded {
                    Button {
                        showHelp = true
                    } label: {
                        Label("How to Collimate", systemImage: "questionmark.circle")
                    }
                } else {
                    NavigationLink {
                        HelpView()
                    } label: {
                        Label("How to Collimate", systemImage: "questionmark.circle")
                    }
                }
                AboutButton()
                if let onDisconnect {
                    Button(role: .destructive) {
                        close()
                        onDisconnect()
                    } label: {
                        Label("Disconnect", systemImage: "xmark.circle")
                    }
                }
                if let changeRole {
                    Button {
                        close()
                        changeRole()
                    } label: {
                        Label("Change Role", systemImage: "arrow.left.arrow.right")
                    }
                }
            } footer: {
                Text(AboutContent.version).foregroundStyle(.secondaryText)
            }
        }
        .formStyle(.grouped)
        .sheet(isPresented: $showHistory) {
            NavigationStack {
                historyView
                    #if os(iOS)
                    .navigationBarTitleDisplayMode(.inline)
                    #endif
                    .toolbar {
                        ToolbarItem(placement: .confirmationAction) { Button("Done") { showHistory = false } }
                    }
            }
            .observingTheme(night ? .night : .day)
            .presentationBackground(.black)
        }
        .sheet(isPresented: $showHelp) {
            NavigationStack {
                HelpView()
                    #if os(iOS)
                    .navigationBarTitleDisplayMode(.inline)
                    #endif
                    .toolbar {
                        ToolbarItem(placement: .confirmationAction) { Button("Done") { showHelp = false } }
                    }
            }
            .observingTheme(night ? .night : .day)
            .presentationBackground(.black)
            .frame(minWidth: 420, minHeight: 560)
        }
    }

    /// Closes the settings when they are shown on their own.
    private func close() {
        if !isEmbedded { dismiss() }
    }

    /// Turns listening for "done" on or off, asking for permission first.
    /// - Parameter on: Whether to listen.
    private func setListenForDone(_ on: Bool) {
        guard on else {
            listenForDone = false
            return
        }
        Task {
            let allowed = await VoiceCommandSettings.requestPermission()
            voicePermissionDenied = !allowed
            listenForDone = allowed
        }
    }

    private var toleranceText: String {
        let th = CollimationThresholds.threshold(for: surface.analysisMode, tolerance: surface.tolerance)
        let what = surface.analysisMode == .coarse ? "shadow offset" : "ring asymmetry"
        return "Collimated when the \(what) stays under \(th.formatted(.percent.precision(.fractionLength(1)))) for 3 seconds. Strict asks for more; Relaxed suits poor seeing."
    }

    /// Shown only on the scope camera, so "this iPhone" / "this Mac" is the scope camera.
    static var remoteControlFooter: String {
        #if os(macOS)
        "Bluetooth lets a remote (an iPad, an iPhone or another Mac) connect without WiFi, for example while this Mac is on the SkyPortal WiFi; its image is smaller and updates less often. Remotes that have entered this Mac's PIN connect without one."
        #else
        "Bluetooth lets a remote (an iPad, a Mac or another iPhone) connect without WiFi, for example while this iPhone is on the SkyPortal WiFi; its image is smaller and updates less often. Remotes that have entered this iPhone's PIN connect without one."
        #endif
    }
}
