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

    public init(surface: S, connectedTo: String? = nil, onDisconnect: (() -> Void)? = nil) {
        self.surface = surface
        self.connectedTo = connectedTo
        self.onDisconnect = onDisconnect
    }

    public var body: some View {
        ZStack {
            LiveStarView(image: surface.latestImage, result: surface.latestResult, estimate: surface.estimate)
                .ignoresSafeArea()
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
        .colorMultiply(surface.observingMode.tint)
        .environment(\.colorScheme, .dark)
        .sheet(isPresented: $showControls) {
            NavigationStack {
                CameraControlsView(surface: surface)
                    .navigationTitle("Camera")
                    .toolbar {
                        ToolbarItem(placement: .confirmationAction) { Button("Done") { showControls = false } }
                    }
            }
            .colorMultiply(surface.observingMode.tint)
            .presentationDetents([.medium, .large])
            .frame(minWidth: 360, minHeight: 420)
        }
    }

    private var statusText: String? {
        if let m = surface.statusMessage { return m }
        return surface.usesSimulatedStar ? "Simulated star" : nil
    }

    private var controlBar: some View {
        HStack(spacing: 12) {
            Picker("Mode", selection: Binding(get: { surface.analysisMode }, set: { surface.setAnalysisMode($0) })) {
                Text("Coarse").tag(AnalysisMode.coarse)
                Text("Fine").tag(AnalysisMode.fine)
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .frame(maxWidth: 220)
            Spacer()
            settingsMenu
            Button {
                showControls = true
            } label: {
                Label("Camera", systemImage: "camera.aperture")
                    .lineLimit(1)
                    .fixedSize()
            }
            .buttonStyle(.borderedProminent)
        }
        .padding(10)
        .background(.black.opacity(0.55), in: RoundedRectangle(cornerRadius: 12))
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
                    .foregroundStyle(.secondary)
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
