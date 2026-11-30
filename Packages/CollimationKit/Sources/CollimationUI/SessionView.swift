import CollimationCore
import SwiftUI

/// The main collimation screen: live image, overlay, readout and controls.
public struct SessionView<S: ControlSurface>: View {
    let surface: S
    @State private var showControls = false

    public init(surface: S) {
        self.surface = surface
    }

    public var body: some View {
        ZStack {
            LiveStarView(image: surface.latestImage, result: surface.latestResult, estimate: surface.estimate)
                .ignoresSafeArea()
            VStack {
                StatusPanel(
                    mode: surface.analysisMode,
                    result: surface.latestResult,
                    estimate: surface.estimate,
                    framesPerSecond: surface.framesPerSecond,
                    message: statusText,
                    isCollimated: surface.guidance.isCollimated
                )
                .frame(maxWidth: 460, alignment: .leading)
                .frame(maxWidth: .infinity, alignment: .leading)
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
