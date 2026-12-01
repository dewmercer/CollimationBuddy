import CollimationCore
import SwiftUI

/// Leaves the session and returns to the role choice (set by the app).
public struct ChangeRoleAction: Equatable {
    let action: @MainActor () -> Void

    public init(_ action: @escaping @MainActor () -> Void) { self.action = action }

    @MainActor func callAsFunction() { action() }

    /// The app sets one action for its lifetime; comparing as equal avoids needless redraws.
    public static func == (lhs: Self, rhs: Self) -> Bool { true }
}

extension EnvironmentValues {
    @Entry public var changeRole: ChangeRoleAction? = nil
}

/// Session settings. A sheet rather than a system menu so night mode can tint it red.
struct SettingsPanel<S: ControlSurface>: View {
    let surface: S
    /// Remote only.
    var onDisconnect: (() -> Void)?
    @Environment(\.dismiss) private var dismiss
    @Environment(\.changeRole) private var changeRole

    var body: some View {
        Form {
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
                Button {
                    dismiss()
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
                Toggle(isOn: Binding(get: { surface.soundCues }, set: { surface.setSoundCues($0) })) {
                    Label("Sound When Collimated", systemImage: "speaker.wave.2")
                }
            } header: {
                Text("Collimation (\(surface.analysisMode == .coarse ? "Coarse" : "Fine"))")
            } footer: {
                Text(toleranceText).foregroundStyle(.secondaryText)
            }

            Section {
                Toggle(isOn: Binding(get: { surface.recordedFrames != nil }, set: { surface.setRecording($0) })) {
                    Label("Record Frames", systemImage: "record.circle")
                }
                if let n = surface.recordedFrames {
                    LabeledContent("Saved", value: "\(n) of \(FrameRecorder.maxFrames) frames")
                }
            } header: {
                Text("Recording")
            } footer: {
                Text("Saves what the camera sees, about 3 frames a second, on the scope-camera iPhone in Files › On My iPhone › CollimationBuddy › Recordings. A minute of a real star in Coarse and in Fine mode helps tune when the app says \"Collimated\".")
                    .foregroundStyle(.secondaryText)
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
                NavigationLink {
                    HelpView()
                } label: {
                    Label("How to Collimate", systemImage: "questionmark.circle")
                }
                if let onDisconnect {
                    Button(role: .destructive) {
                        dismiss()
                        onDisconnect()
                    } label: {
                        Label("Disconnect", systemImage: "xmark.circle")
                    }
                }
                if let changeRole {
                    Button {
                        dismiss()
                        changeRole()
                    } label: {
                        Label("Change Role", systemImage: "arrow.left.arrow.right")
                    }
                }
            } footer: {
                Text("CollimationBuddy \(Self.version)").foregroundStyle(.secondaryText)
            }
        }
        .formStyle(.grouped)
    }

    private var toleranceText: String {
        let th = CollimationThresholds.threshold(for: surface.analysisMode, tolerance: surface.tolerance)
        let what = surface.analysisMode == .coarse ? "shadow offset" : "ring asymmetry"
        return "Collimated when the \(what) stays under \(th.formatted(.percent.precision(.fractionLength(1)))) for 3 seconds. Strict asks for more; Relaxed suits poor seeing."
    }

    static var version: String {
        let info = Bundle.main.infoDictionary
        let v = info?["CFBundleShortVersionString"] as? String ?? "?"
        let b = info?["CFBundleVersion"] as? String ?? "?"
        return "\(v) (\(b))"
    }
}
