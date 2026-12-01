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
    /// Arrow key held down (hardware keyboard / Mac): jogs like the on-screen pad.
    @State private var heldKey: JogDirection?
    @FocusState private var focused: Bool

    public init(surface: S, connectedTo: String? = nil, onDisconnect: (() -> Void)? = nil) {
        self.surface = surface
        self.connectedTo = connectedTo
        self.onDisconnect = onDisconnect
    }

    public var body: some View {
        ZStack {
            LiveStarView(image: surface.latestImage, result: surface.latestResult, estimate: surface.estimate)
                .ignoresSafeArea()
            if surface.mount.connection.isConnected {
                MountOverlay(surface: surface, imageSize: imageSize)
                    .ignoresSafeArea() // same frame as the image
                    .transition(.opacity)
            }
            VStack {
                HStack(alignment: .top, spacing: 12) {
                    StatusPanel(
                        mode: surface.analysisMode,
                        result: surface.latestResult,
                        estimate: surface.estimate,
                        framesPerSecond: surface.framesPerSecond,
                        message: statusText,
                        isCollimated: surface.guidance.isCollimated,
                        remoteViewers: onDisconnect == nil ? surface.remoteViewers : 0
                    )
                    .frame(maxWidth: 460, alignment: .leading)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    if let onDisconnect {
                        disconnectButton(onDisconnect)
                    }
                }
                Spacer()
                GuidancePanel(surface: surface)
                    .frame(maxWidth: .infinity, alignment: .leading)
                controlBar
            }
            .padding()
        }
        .observingTheme(surface.observingMode)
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
        .sheet(isPresented: $showMount) {
            NavigationStack {
                MountPanel(surface: surface)
                    .navigationTitle("Mount")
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
            .frame(minWidth: 380, minHeight: 520)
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
            .frame(minWidth: 360, minHeight: 420)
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
        default: break
        }
        return surface.usesSimulatedStar ? "Simulated star" : nil
    }

    /// Full labels when they fit; on narrow screens the Camera button drops its title.
    private var controlBar: some View {
        ViewThatFits(in: .horizontal) {
            controlBarContent(compact: false)
            controlBarContent(compact: true)
        }
        .padding(10)
        .background(.black.opacity(0.55), in: RoundedRectangle(cornerRadius: 12))
    }

    private func controlBarContent(compact: Bool) -> some View {
        HStack(spacing: 12) {
            Picker("Mode", selection: Binding(get: { surface.analysisMode }, set: { surface.setAnalysisMode($0) })) {
                Text("Coarse").tag(AnalysisMode.coarse)
                Text("Fine").tag(AnalysisMode.fine)
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .fixedSize()
            Spacer()
            settingsMenu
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

    private static func jogDirection(_ key: KeyEquivalent) -> JogDirection? {
        switch key {
        case .upArrow: .up
        case .downArrow: .down
        case .leftArrow: .left
        case .rightArrow: .right
        default: nil
        }
    }

    /// Remote only: who we are connected to, and a way out.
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

    /// Session settings: observing mode (night sky / artificial star) and the simulated star.
    private var settingsMenu: some View {
        Menu {
            Picker("Observing", selection: Binding(get: { surface.observingMode }, set: { surface.setObservingMode($0) })) {
                ForEach(ObservingMode.allCases) { mode in
                    Label(mode == .night ? "Night (real star)" : "Day (artificial star)", systemImage: mode.systemImage)
                        .tag(mode)
                }
            }
            .pickerStyle(.inline)
            Divider()
            Section("Screws (\(surface.analysisMode == .coarse ? "Coarse" : "Fine"))") {
                Button {
                    surface.startScrewCalibration()
                } label: {
                    Label(surface.guidance.isCalibrated ? "Recalibrate Screws" : "Calibrate Screws", systemImage: "scope")
                }
                if surface.guidance.isCalibrated {
                    Button(role: .destructive) {
                        surface.clearScrewCalibration()
                    } label: {
                        Label("Clear Calibration", systemImage: "trash")
                    }
                }
            }
            Divider()
            Toggle(isOn: Binding(get: { surface.soundCues }, set: { surface.setSoundCues($0) })) {
                Label("Sound When Collimated", systemImage: "speaker.wave.2")
            }
            Toggle(isOn: Binding(get: { surface.usesSimulatedStar }, set: { surface.setUsesSimulatedStar($0) })) {
                Label("Simulated Star", systemImage: "sparkles")
            }

        } label: {
            Label("Settings", systemImage: "gearshape")
                .labelStyle(.iconOnly)
        }
        .buttonStyle(.bordered)
        .accessibilityLabel("Settings")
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

    func makeBody(configuration: Configuration) -> some View {
        if compact {
            configuration.icon
        } else {
            Label(configuration)
        }
    }
}
