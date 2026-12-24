// Packages/CollimationKit/Sources/CollimationUI/MountPanel.swift
//
// Purpose:
//   The mount controls: connecting, the arrows, calibrating, recentering and the log.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import SwiftUI

/// SkyPortal mount control: connection, jog pad, calibration, recentering and the protocol log.
struct MountPanel<S: ControlSurface>: View {
    let surface: S
    @State private var showLog = false
    @State private var showStars = false

    private var mount: MountState { surface.mount }

    var body: some View {
        Form {
            Section {
                connectionRow
            } header: {
                Text("Scope Connection")
            } footer: {
                Text(mount.isSimulated || surface.usesSimulatedStar
                     ? "The simulated mount moves the simulated star."
                     : "Join the scope camera (the iPhone or Mac at the telescope) to the SkyPortal WiFi (Direct mode). SkyPortal accepts one device, so remotes connect through the scope camera.")
                    .foregroundStyle(.secondaryText)
            }

            // Before the stars, so that the arrows show in a half-height sheet.
            if mount.connection.isConnected {
                Section {
                    JogPad(surface: surface)
                        .frame(maxWidth: .infinity)
                        .padding(.vertical, 4)
                    Stepper(value: Binding(get: { mount.jogRate }, set: { surface.setJogRate($0) }), in: SlewRate.range) {
                        LabeledContent("Speed", value: "\(mount.jogRate)")
                    }
                } header: {
                    HStack {
                        Text("Move")
                        Spacer()
                        // Beside the title, where it takes no room of its own.
                        if mount.activity == .jogging { Text(activityText) }
                    }
                    .lineLimit(1)
                } footer: {
                    Text(mount.isCalibrated
                         ? "Hold an arrow to move the star that way on screen."
                         : "Before the mount is calibrated, left/right drive azimuth and up/down drive altitude.")
                        .foregroundStyle(.secondaryText)
                }
            }

            Section {
                Button { showStars = true } label: {
                    Label("Find a Star to Collimate On", systemImage: "sparkles")
                }
            } footer: {
                Text("Suggests bright stars that are up now and, once the mount is synced on one, slews to them.")
                    .foregroundStyle(.secondaryText)
            }

            if mount.connection.isConnected {
                Section {
                    Button {
                        surface.calibrateMount()
                    } label: {
                        Label(mount.isCalibrated ? "Recalibrate Mount" : "Calibrate Mount", systemImage: "scope")
                    }
                    .disabled(isBusy)
                    Button {
                        surface.recenter()
                    } label: {
                        Label("Recenter Star", systemImage: "dot.circle.viewfinder")
                    }
                    .disabled(isBusy || !mount.isCalibrated)
                    .keyboardShortcut("r", modifiers: [])
                    Toggle(isOn: Binding(get: { mount.keepCentered }, set: { surface.setKeepCentered($0) })) {
                        Label("Keep Centered", systemImage: "scope")
                    }
                    .disabled(!mount.isCalibrated)
                    Toggle(isOn: Binding(get: { surface.autoRecenter }, set: { surface.setAutoRecenter($0) })) {
                        Label("Recenter While Collimating", systemImage: "arrow.triangle.2.circlepath")
                    }
                    .disabled(!mount.isCalibrated)
                    if mount.isCalibrated {
                        Button(role: .destructive) {
                            surface.clearMountCalibration()
                        } label: {
                            Label("Clear Mount Calibration", systemImage: "trash")
                        }
                        .disabled(isBusy)
                    }
                } header: {
                    Text("Centering")
                } footer: {
                    Text("Recenter While Collimating puts the star back in the middle before each screw-calibration measurement and whenever it wanders off center while you adjust the screws (an off-center star shows coma that skews the reading). Calibrating moves each axis briefly and watches the star, so start with the star in view. Recalibrate after changing zoom a lot, the lens, or how the camera sits on the telescope.")
                        .foregroundStyle(.secondaryText)
                }
            }

            Section("Protocol Log") {
                if mount.connection.isConnected {
                    Button {
                        surface.probeMount()
                    } label: {
                        Label("Read Positions", systemImage: "waveform.path.ecg")
                    }
                }
                DisclosureGroup("\(surface.mountLog.count) messages", isExpanded: $showLog) {
                    ForEach(surface.mountLog.suffix(60).reversed()) { entry in
                        Text(Self.format(entry))
                            .font(.caption.monospaced())
                            .foregroundStyle(Self.color(entry.kind))
                            .textSelection(.enabled)
                    }
                }
            }
        }
        .formStyle(.grouped)
        .sheet(isPresented: $showStars) {
            NavigationStack {
                StarGuideView(surface: surface)
                    .navigationTitle("Stars")
                    #if os(iOS)
                    .navigationBarTitleDisplayMode(.inline)
                    #endif
                    .toolbar {
                        ToolbarItem(placement: .confirmationAction) { Button("Done") { showStars = false } }
                    }
            }
            .observingTheme(surface.observingMode)
            .presentationBackground(.black)
            .presentationDetents([.large])
            .macSheetSize(minWidth: 420, minHeight: 560)
        }
    }

    private var isBusy: Bool {
        switch mount.activity {
        case .calibrating, .recentering, .searching, .slewing: true
        default: false
        }
    }

    @ViewBuilder private var connectionRow: some View {
        HStack {
            VStack(alignment: .leading, spacing: 2) {
                Text(connectionTitle)
                if let detail = connectionDetail {
                    Text(detail).font(.caption).foregroundStyle(.secondaryText)
                }
            }
            Spacer()
            switch mount.connection {
            case .connecting:
                ProgressView()
            case .reconnecting:
                ProgressView()
                Button("Cancel", role: .destructive) { surface.disconnectMount() }
            case .connected:
                Button("Disconnect", role: .destructive) { surface.disconnectMount() }
            case .disconnected, .failed:
                Button("Connect") { surface.connectMount() }
                    .prominentButton()
            }
        }
        if let message = mount.message {
            Label(message, systemImage: "info.circle")
                .font(.callout)
        }
        // Not for a jog: a row that came and went with the press would move the arrows. An arrow pushed off
        // screen ends the jog, which would take the row away and bring the arrow back, without end.
        if mount.activity != .idle, mount.activity != .jogging {
            HStack {
                Text(activityText)
                Spacer()
                Button("Stop", role: .destructive) { surface.stopMount() }
                    .prominentButton()
                    .keyboardShortcut(.space, modifiers: [])
            }
        }
    }

    private var connectionTitle: String {
        switch mount.connection {
        case .disconnected: "Not connected"
        case .connecting: "Connecting…"
        case .reconnecting: "Reconnecting…"
        case .connected: mount.isSimulated ? "Simulated mount" : "SkyPortal connected"
        case .failed: "Connection failed"
        }
    }

    private var connectionDetail: String? {
        switch mount.connection {
        case .connected(let d): mount.isSimulated ? nil : "Motors \(d)"
        case .failed(let why), .reconnecting(let why): why
        default: nil
        }
    }

    private var activityText: String {
        switch mount.activity {
        case .idle: ""
        case .jogging: "Moving…"
        case .calibrating(let step): "Calibrating: \(step)"
        case .recentering(let i): "Recentering (move \(i))…"
        case .searching(let k, let n): "Searching for the star (\(k) of \(n))…"
        case .slewing(let name): "Going to \(name)…"
        }
    }

    /// A line of the mount's log as text.
    /// - Parameter e: The line.
    /// - Returns: The time, a sign for its kind and the text.
    static func format(_ e: MountLogEntry) -> String {
        let t = e.time.formatted(.dateTime.hour(.twoDigits(amPM: .omitted)).minute().second())
        let arrow = switch e.kind {
        case .sent: "→"
        case .received: "←"
        case .echo: "↺"
        case .info: "•"
        case .error: "!"
        }
        return "\(t) \(arrow) \(e.text)"
    }

    /// The color of a line in the mount's log.
    /// - Parameter kind: The kind of line.
    /// - Returns: The color.
    static func color(_ kind: MountLogEntry.Kind) -> Color {
        switch kind {
        case .error: .red
        case .echo: .secondaryText
        default: .primary
        }
    }
}

/// Four press-and-hold arrows around a stop button.
struct JogPad<S: ControlSurface>: View {
    let surface: S
    var size: CGFloat = 56

    var body: some View {
        Grid(horizontalSpacing: size * 0.18, verticalSpacing: size * 0.18) {
            GridRow {
                Color.clear.frame(width: size, height: size)
                JogButton(surface: surface, direction: .up, size: size)
                Color.clear.frame(width: size, height: size)
            }
            GridRow {
                JogButton(surface: surface, direction: .left, size: size)
                Button {
                    surface.stopMount()
                } label: {
                    Image(systemName: "stop.fill")
                        .font(size < 50 ? .body : .title3)
                        .frame(width: size, height: size)
                }
                .buttonStyle(.plain)
                .background(Color.red.opacity(0.35), in: Circle())
                .accessibilityLabel("Stop mount")
                JogButton(surface: surface, direction: .right, size: size)
            }
            GridRow {
                Color.clear.frame(width: size, height: size)
                JogButton(surface: surface, direction: .down, size: size)
                Color.clear.frame(width: size, height: size)
            }
        }
    }
}

/// Arrows around the edges of the camera image while the mount is connected (each points the
/// way it moves the star), with Recenter beside the bottom arrow once calibrated. The middle of
/// the image stays clear.
struct MountOverlay<S: ControlSurface>: View {
    let surface: S
    /// Pixel size of the image being shown, to find its frame on screen.
    let imageSize: CGSize
    /// Global y of the bottom of the panels at the top and the top of those at the bottom,
    /// so the arrows stay clear of them.
    var topPanelsBottom: CGFloat = 0
    var bottomPanelsTop: CGFloat = .infinity

    private let size: CGFloat = 44

    private var isRecentering: Bool {
        switch surface.mount.activity {
        case .recentering, .searching, .slewing: return true
        default: return false
        }
    }

    var body: some View {
        GeometryReader { geo in
            let rect = LiveStarView.fitRect(width: Int(imageSize.width), height: Int(imageSize.height), in: geo.size)
            let half = size / 2 + 6
            // Just outside the image where there is room, otherwise inside its edge, and clear of
            // the readout at the top and the guidance panel and controls at the bottom.
            let origin = geo.frame(in: .global).minY
            let topClear = topPanelsBottom - origin + half
            let bottomClear = min(bottomPanelsTop - origin, geo.size.height) - half
            let upY = max(rect.minY - half, topClear)
            let downY = max(min(rect.maxY + half, bottomClear), upY + 2 * size)
            let leftX = max(rect.minX + half, half)
            let rightX = min(rect.maxX - half, geo.size.width - half)
            ZStack {
                JogButton(surface: surface, direction: .up, size: size, onImage: true)
                    .position(x: rect.midX, y: upY)
                JogButton(surface: surface, direction: .down, size: size, onImage: true)
                    .position(x: rect.midX, y: downY)
                JogButton(surface: surface, direction: .left, size: size, onImage: true)
                    .position(x: leftX, y: rect.midY)
                JogButton(surface: surface, direction: .right, size: size, onImage: true)
                    .position(x: rightX, y: rect.midY)
                if surface.mount.isCalibrated {
                    recenterButton
                        .position(x: rect.midX + size + 64, y: downY)
                }
            }
        }
    }

    private var recenterButton: some View {
        Button {
            if isRecentering { surface.stopMount() } else { surface.recenter() }
        } label: {
            Label(isRecentering ? "Stop" : "Recenter",
                  systemImage: isRecentering ? "stop.fill" : "dot.circle.viewfinder")
                .font(.callout)
                .lineLimit(1)
                .fixedSize()
        }
        .buttonStyle(.bordered)
        .background(.black.opacity(0.4), in: Capsule())
        .accessibilityLabel(isRecentering ? "Stop recentering" : "Recenter star")
    }
}

/// Moves while pressed. Repeats the jog so the mount keeps going, and stops on release; if the
/// release is lost (e.g. the remote disconnects) the mount stops by itself.
struct JogButton<S: ControlSurface>: View {
    let surface: S
    let direction: JogDirection
    var size: CGFloat = 56
    /// Drawn over the camera image: darker backing so it reads against the star field.
    var onImage = false
    /// Gesture state, because the system can cancel a press (a swipe to the app switcher that starts on
    /// the arrow, say): then `onEnded` never runs, but this still goes back to false.
    @GestureState private var held = false

    var body: some View {
        Image(systemName: "arrowtriangle.\(direction.rawValue).fill")
            .font(size < 50 ? .title3 : .title2)
            .frame(width: size, height: size)
            .background(held ? Color.white.opacity(0.5) : (onImage ? Color.black.opacity(0.45) : Color.white.opacity(0.18)), in: Circle())
            .overlay(Circle().strokeBorder(Color.white.opacity(onImage ? 0.3 : 0), lineWidth: 1))
            .contentShape(Circle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .updating($held) { _, held, _ in held = true }
            )
            .onChange(of: held) { _, isHeld in
                if !isHeld { surface.jog(nil) }
            }
            .task(id: held) {
                guard held else { return }
                while !Task.isCancelled {
                    surface.jog(direction)
                    try? await Task.sleep(for: .milliseconds(250))
                }
            }
            .onDisappear { if held { surface.jog(nil) } }
            .accessibilityElement()
            .accessibilityLabel("Move star \(direction.rawValue)")
            .accessibilityAddTraits(.isButton)
    }
}
