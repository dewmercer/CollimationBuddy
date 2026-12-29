// Packages/CollimationKit/Sources/CollimationUI/SessionView.swift
//
// Purpose:
//   The main screen of a session: the live image with its controls, and a sidebar when there is
//   room.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import SwiftUI

/// The main collimation screen: live image, overlay, readout and controls.
public struct SessionView<S: ControlSurface>: View {
    let surface: S
    /// Remote only: the scope camera's name, shown next to the Disconnect button.
    var connectedTo: String?
    /// Remote only: ends the connection to the scope camera.
    var onDisconnect: (() -> Void)?
    @State private var showControls = false
    @State private var showMount = false
    @State private var showSettings = false
    /// The user is showing where the screws are on the picture.
    @State private var placingScrews = false
    /// Arrow key held down (hardware keyboard / Mac): jogs like the on-screen pad.
    @State private var heldKey: JogDirection?
    @FocusState private var focused: Bool
    @Environment(\.scenePhase) private var scenePhase
    #if os(macOS)
    @Environment(\.appearsActive) private var windowIsActive
    #endif
    @State private var layoutWidth: CGFloat = 0
    @State private var sidebarTab: SessionSidebarTab = .mount
    /// The mode shown, kept for the Mac's About window.
    @AppStorage(ShownObservingMode.key) private var shownMode: ObservingMode = .day

    /// Wide enough for the image beside a sidebar of controls (iPad in landscape, a wide Mac window).
    static var sidebarThreshold: CGFloat { 900 }
    /// Width of the sidebar in points.
    static var sidebarWidth: CGFloat { 380 }
    private var usesSidebar: Bool { layoutWidth >= Self.sidebarThreshold }

    /// The screen of a session.
    /// - Parameters:
    ///   - surface: The session.
    ///   - connectedTo: The scope camera's name on a remote, or nil on the scope camera itself.
    ///   - onDisconnect: What the Disconnect button does, or nil for no button.
    public init(surface: S, connectedTo: String? = nil, onDisconnect: (() -> Void)? = nil) {
        self.surface = surface
        self.connectedTo = connectedTo
        self.onDisconnect = onDisconnect
    }

    public var body: some View {
        Group {
            if usesSidebar {
                HStack(spacing: 0) {
                    imageArea(withSidebar: true)
                    Divider()
                    SessionSidebar(surface: surface, connectedTo: connectedTo, onDisconnect: onDisconnect,
                                   placeScrews: { placingScrews = true }, tab: $sidebarTab)
                        .frame(width: Self.sidebarWidth)
                }
            } else {
                imageArea(withSidebar: false)
            }
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { layoutWidth = $0 }
        .speaksGuidance(of: surface)
        .onChange(of: usesSidebar) { _, wide in
            // The sidebar shows these panels itself.
            if wide { showControls = false; showMount = false; showSettings = false }
        }
        .observingTheme(surface.observingMode)
        .onChange(of: surface.observingMode, initial: true) { _, mode in shownMode = mode }
        .focusable()
        .focusEffectDisabled()
        .focused($focused)
        .onAppear { focused = true }
        .onKeyPress(keys: [.upArrow, .downArrow, .leftArrow, .rightArrow], phases: [.down, .up]) { press in
            guard surface.mount.connection.isConnected, let dir = Self.jogDirection(press.key) else { return .ignored }
            if press.phase == .down {
                heldKey = dir
            } else if heldKey == dir {
                heldKey = nil
            }
            return .handled
        }
        .onKeyPress(.space) {
            guard surface.mount.connection.isConnected else { return .ignored }
            heldKey = nil
            surface.stopMount()
            return .handled
        }
        .onKeyPress("r") {
            guard surface.mount.isCalibrated, surface.mount.activity == .idle else { return .ignored }
            surface.recenter()
            return .handled
        }
        // Something else has the keyboard now (a sheet, another window or app), so the key's release
        // would not arrive here: end the move.
        .onChange(of: focused) { _, on in if !on { heldKey = nil } }
        .onChange(of: scenePhase) { _, phase in if phase != .active { heldKey = nil } }
        #if os(macOS)
        .onChange(of: windowIsActive) { _, active in if !active { heldKey = nil } }
        #endif
        .onChange(of: heldKey) { old, new in
            if old != nil, new == nil { surface.jog(nil) }
        }
        .task(id: heldKey) {
            guard let dir = heldKey else { return }
            while !Task.isCancelled {
                surface.jog(dir)
                try? await Task.sleep(for: .milliseconds(250))
            }
        }
        #if os(iOS)
        .toolbar(.hidden, for: .navigationBar) // Change Role lives in Settings, where night mode tints it
        #endif
        .sheet(isPresented: $showSettings) {
            NavigationStack {
                SettingsPanel(surface: surface, placeScrews: { placingScrews = true }, onDisconnect: onDisconnect)
                    .navigationTitle("Settings")
                    #if os(iOS)
                    .navigationBarTitleDisplayMode(.inline)
                    #endif
                    .toolbar {
                        ToolbarItem(placement: .confirmationAction) { Button("Done") { showSettings = false } }
                    }
            }
            .observingTheme(surface.observingMode)
            .presentationBackground(.black)
            .presentationDetents([.large])
            .macSheetSize(minWidth: 420, minHeight: 560)
        }
        .sheet(isPresented: $showMount) {
            NavigationStack {
                MountPanel(surface: surface)
                    .navigationTitle("Scope Connection")
                    #if os(iOS)
                    .navigationBarTitleDisplayMode(.inline)
                    #endif
                    .toolbar {
                        ToolbarItem(placement: .confirmationAction) { Button("Done") { showMount = false } }
                    }
            }
            .observingTheme(surface.observingMode)
            // The system's glass sheet background is outside the night tint: keep it black.
            .presentationBackground(.black)
            .presentationDetents([.medium, .large])
            .macSheetSize(minWidth: 380, minHeight: 520)
        }
        .sheet(isPresented: $showControls) {
            NavigationStack {
                CameraControlsView(surface: surface)
                    .navigationTitle("Camera")
                    .toolbar {
                        ToolbarItem(placement: .confirmationAction) { Button("Done") { showControls = false } }
                    }
            }
            .observingTheme(surface.observingMode)
            // The system's glass sheet background is outside the night tint: keep it black.
            .presentationBackground(.black)
            .presentationDetents([.medium, .large])
            .macSheetSize(minWidth: 360, minHeight: 420)
        }
    }

    /// The live image with its overlays.
    /// - Parameter withSidebar: Whether the sidebar is shown.
    /// - Returns: The view.
    private func imageArea(withSidebar: Bool) -> some View {
        SessionImageArea(surface: surface, connectedTo: connectedTo, onDisconnect: onDisconnect, withSidebar: withSidebar,
                         showControls: $showControls, showMount: $showMount, showSettings: $showSettings,
                         placingScrews: $placingScrews)
    }

    /// The direction of an arrow key.
    /// - Parameter key: The key.
    /// - Returns: The direction, or nil for any other key.
    private static func jogDirection(_ key: KeyEquivalent) -> JogDirection? {
        switch key {
        case .upArrow: .up
        case .downArrow: .down
        case .leftArrow: .left
        case .rightArrow: .right
        default: nil
        }
    }
}

/// The live image with its overlays. Without the sidebar it also carries the guidance and controls.
/// A view of its own because it redraws with every camera frame: when `SessionView` did, each frame also
/// updated the open sheet, and a tap in one of its menus was often lost.
private struct SessionImageArea<S: ControlSurface>: View {
    let surface: S
    /// Remote only: the scope camera's name.
    let connectedTo: String?
    /// Remote only: ends the connection to the scope camera.
    let onDisconnect: (() -> Void)?
    /// Whether the sidebar is shown.
    let withSidebar: Bool
    @Binding var showControls: Bool
    @Binding var showMount: Bool
    @Binding var showSettings: Bool
    @Binding var placingScrews: Bool
    @AppStorage("showStarInset") private var showStarInset = true
    /// Global edges of the panels over the image, to keep the jog arrows clear of them.
    @State private var topPanelsBottom: CGFloat = 0
    @State private var bottomPanelsTop: CGFloat = .infinity

    var body: some View {
        ZStack {
            LiveStarView(image: surface.latestImage, result: surface.latestResult, estimate: surface.estimate,
                         tolerance: surface.tolerance)
                .ignoresSafeArea()
            if placingScrews {
                ScrewPlacementView(surface: surface, imageSize: imageSize,
                                   topPanelsBottom: topPanelsBottom, bottomPanelsTop: bottomPanelsTop)
                    .ignoresSafeArea()
            } else if let placement = surface.screwPlacement, let outline = surface.latestResult?.outline {
                ScrewMarksView(marks: placement.marks(for: surface.guidance), outline: outline, imageSize: imageSize,
                               topPanelsBottom: topPanelsBottom,
                               bottomPanelsTop: withSidebar ? .infinity : bottomPanelsTop)
                    .ignoresSafeArea() // same frame as the image
            }
            // While placing the screws, the arrows would be in the way; a mount that moves keeps them.
            if surface.mount.connection.isConnected, !placingScrews || surface.mount.activity != .idle {
                MountOverlay(surface: surface, imageSize: imageSize,
                             topPanelsBottom: topPanelsBottom,
                             bottomPanelsTop: withSidebar ? .infinity : bottomPanelsTop)
                    .ignoresSafeArea() // same frame as the image
                    .transition(.opacity)
            }
            VStack {
                HStack(alignment: .top, spacing: 12) {
                    VStack(alignment: .leading, spacing: 10) {
                        StatusPanel(
                            mode: surface.analysisMode,
                            result: surface.latestResult,
                            estimate: surface.estimate,
                            framesPerSecond: surface.framesPerSecond,
                            message: statusText,
                            isCollimated: surface.guidance.isCollimated,
                            remoteViewers: onDisconnect == nil ? surface.remoteViewers : 0,
                            tolerance: surface.tolerance,
                            recordedFrames: surface.recordedFrames,
                            seeing: surface.seeing
                        )
                        .frame(maxWidth: 460, alignment: .leading)
                        if surface.analysisMode == .fine, let focus = surface.focus {
                            FocusMeter(focus: focus) { surface.resetFocus() }
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    VStack(alignment: .trailing, spacing: 10) {
                        if !withSidebar, let onDisconnect {
                            disconnectButton(onDisconnect)
                        }
                        if showStarInset, let image = surface.latestImage, let result = surface.latestResult {
                            StarInset(image: image, result: result, size: withSidebar ? 200 : 130)
                        }
                    }
                }
                .onGeometryChange(for: CGFloat.self) { $0.frame(in: .global).maxY } action: { topPanelsBottom = $0 }
                Spacer()
                if placingScrews {
                    ScrewPlacementPanel(surface: surface) { placingScrews = false }
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .onGeometryChange(for: CGFloat.self) { $0.frame(in: .global).minY } action: { bottomPanelsTop = $0 }
                } else if !withSidebar {
                    VStack {
                        GuidancePanel(surface: surface) { placingScrews = true }
                            .frame(maxWidth: .infinity, alignment: .leading)
                        controlBar
                    }
                    .onGeometryChange(for: CGFloat.self) { $0.frame(in: .global).minY } action: { bottomPanelsTop = $0 }
                }
            }
            .padding()
        }
    }

    private var imageSize: CGSize {
        guard let image = surface.latestImage else { return CGSize(width: 16, height: 9) }
        return CGSize(width: image.width, height: image.height)
    }

    private var statusText: String? {
        if let m = surface.statusMessage { return m }
        switch surface.mount.activity {
        case .calibrating: return "Calibrating mount…"
        case .recentering: return "Recentering…"
        case .searching: return "Searching for the star…"
        case .slewing(let name): return "Going to \(name)…"
        default: break
        }
        return surface.usesSimulatedStar ? "Simulated star" : nil
    }

    /// Full labels when they fit; on narrow screens the Camera button drops its title, then the gaps shrink.
    private var controlBar: some View {
        ViewThatFits(in: .horizontal) {
            controlBarContent(compact: false)
            controlBarContent(compact: true)
            controlBarContent(compact: true, spacing: 5)
        }
        .padding(10)
        .background(.black.opacity(0.55), in: RoundedRectangle(cornerRadius: 12))
    }

    /// The mode picker and the buttons below the image.
    /// - Parameters:
    ///   - compact: Whether to show the buttons as icons only.
    ///   - spacing: The gap between the controls, in points.
    /// - Returns: The view.
    private func controlBarContent(compact: Bool, spacing: CGFloat = 12) -> some View {
        HStack(spacing: spacing) {
            Picker("Mode", selection: Binding(get: { surface.analysisMode }, set: { surface.setAnalysisMode($0) })) {
                Text("Coarse").tag(AnalysisMode.coarse)
                Text("Fine").tag(AnalysisMode.fine)
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .fixedSize()
            Spacer(minLength: 0)
            ObservingModeButton(surface: surface)
            settingsButton
            Button {
                showMount = true
            } label: {
                Label("Mount", systemImage: "move.3d")
                    .labelStyle(.iconOnly)
            }
            .buttonStyle(.bordered)
            .tint(mountButtonTint)
            .accessibilityLabel("Mount")
            Button {
                showControls = true
            } label: {
                Label("Camera", systemImage: "camera.aperture")
                    .labelStyle(CompactLabelStyle(compact: compact))
                    .lineLimit(1)
                    .fixedSize()
            }
            .prominentButton()
            .accessibilityLabel("Camera")
        }
    }

    /// Green when connected, except at night where only brightness survives the red tint.
    private var mountButtonTint: Color {
        if surface.observingMode == .night { return .white }
        return surface.mount.connection.isConnected ? .green : .accentColor
    }

    /// Remote only: who we are connected to, and a way out.
    /// - Parameter action: What the button does.
    /// - Returns: The view.
    private func disconnectButton(_ action: @escaping () -> Void) -> some View {
        VStack(alignment: .trailing, spacing: 4) {
            Button(role: .destructive, action: action) {
                Label("Disconnect", systemImage: "xmark.circle.fill")
                    .lineLimit(1)
                    .fixedSize()
            }
            .buttonStyle(.bordered)
            if let connectedTo {
                Label(connectedTo, systemImage: "dot.radiowaves.left.and.right")
                    .font(.caption)
                    .foregroundStyle(.secondaryText)
                    .lineLimit(1)
            }
        }
        .padding(8)
        .background(.black.opacity(0.55), in: RoundedRectangle(cornerRadius: 12))
    }

    /// Opens the settings sheet (a sheet, not a system menu, so night mode can tint it).
    private var settingsButton: some View {
        Button {
            showSettings = true
        } label: {
            Label("Settings", systemImage: "gearshape")
                .labelStyle(.iconOnly)
        }
        .buttonStyle(.bordered)
        .accessibilityLabel("Settings")
    }
}

/// Switches between day and night mode; its icon shows the mode it switches to.
private struct ObservingModeButton<S: ControlSurface>: View {
    let surface: S

    var body: some View {
        Button {
            surface.setObservingMode(surface.observingMode.other)
        } label: {
            Label(surface.observingMode.switchTitle, systemImage: surface.observingMode.other.systemImage)
                .labelStyle(.iconOnly)
        }
        .buttonStyle(.bordered)
        .accessibilityLabel(surface.observingMode.switchTitle)
        .help(surface.observingMode.switchTitle)
    }
}

enum SessionSidebarTab: String, CaseIterable, Identifiable {
    case mount, camera, settings

    var id: Self { self }

    var title: String {
        switch self {
        case .mount: "Mount"
        case .camera: "Camera"
        case .settings: "Settings"
        }
    }
}

/// Wide layout: mode, guidance and every panel beside the image instead of in sheets.
struct SessionSidebar<S: ControlSurface>: View {
    let surface: S
    var connectedTo: String?
    var onDisconnect: (() -> Void)?
    /// Lets the user show where the screws are on the picture.
    let placeScrews: () -> Void
    @Binding var tab: SessionSidebarTab

    var body: some View {
        VStack(spacing: 0) {
            VStack(alignment: .leading, spacing: 12) {
                if let onDisconnect {
                    HStack {
                        if let connectedTo {
                            Label(connectedTo, systemImage: "dot.radiowaves.left.and.right")
                                .font(.callout)
                                .foregroundStyle(.secondaryText)
                                .lineLimit(1)
                        }
                        Spacer()
                        Button(role: .destructive, action: onDisconnect) {
                            Label("Disconnect", systemImage: "xmark.circle.fill")
                                .lineLimit(1)
                                .fixedSize()
                        }
                        .buttonStyle(.bordered)
                    }
                }
                HStack(spacing: 12) {
                    Picker("Mode", selection: Binding(get: { surface.analysisMode }, set: { surface.setAnalysisMode($0) })) {
                        Text("Coarse").tag(AnalysisMode.coarse)
                        Text("Fine").tag(AnalysisMode.fine)
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    ObservingModeButton(surface: surface)
                }
                GuidancePanel(surface: surface, placeScrews: placeScrews)
                    .frame(maxWidth: .infinity, alignment: .leading)
                Picker("Panel", selection: $tab) {
                    ForEach(SessionSidebarTab.allCases) { Text($0.title).tag($0) }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .accessibilityIdentifier("Sidebar Panel")
            }
            .padding()
            Group {
                switch tab {
                case .mount: MountPanel(surface: surface)
                case .camera: CameraControlsView(surface: surface)
                case .settings: SettingsPanel(surface: surface, placeScrews: placeScrews, onDisconnect: onDisconnect, isEmbedded: true)
                }
            }
            .frame(maxHeight: .infinity)
        }
        .background(.black)
    }
}

extension ObservingMode {
    /// Night multiplies everything down to deep red to preserve dark adaptation; day leaves colors alone.
    public var tint: Color {
        switch self {
        case .night: Color(red: 1, green: 0.12, blue: 0.12)
        case .day: .white
        }
    }
}

/// Icon only when `compact`, otherwise title and icon.
struct CompactLabelStyle: LabelStyle {
    let compact: Bool

    /// Shows only the icon when space is short.
    /// - Parameter configuration: The label.
    /// - Returns: The view.
    func makeBody(configuration: Configuration) -> some View {
        if compact {
            configuration.icon
        } else {
            Label(configuration)
        }
    }
}
