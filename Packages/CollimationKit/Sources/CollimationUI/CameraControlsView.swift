import CollimationCore
import Foundation
import SwiftUI

/// Manual camera controls (exposure, ISO, zoom, focus, lens).
public struct CameraControlsView<S: ControlSurface>: View {
    let surface: S

    public init(surface: S) {
        self.surface = surface
    }

    public var body: some View {
        Form {
            Section("Exposure") {
                Toggle("Auto exposure", isOn: Binding(get: { surface.autoExposure }, set: { surface.setAutoExposure($0) }))
                if let caps = surface.cameraCapabilities {
                    let maxExp = min(caps.exposureRange.upperBound, 1)
                    LabeledContent("Exposure") { Text(Self.formatExposure(surface.cameraSettings.exposureDuration)).monospacedDigit() }
                    Slider(value: logBinding(\.exposureDuration), in: log10(caps.exposureRange.lowerBound)...log10(maxExp))
                        .disabled(surface.autoExposure)
                    if caps.sensitivity == .gain {
                        LabeledContent("Gain") { Text("\(ZWOGain.gain(isoEquivalent: surface.cameraSettings.iso))").monospacedDigit() }
                    } else {
                        LabeledContent("ISO") { Text("\(Int(surface.cameraSettings.iso.rounded()))").monospacedDigit() }
                    }
                    Slider(value: logBinding(\.iso), in: log10(caps.isoRange.lowerBound)...log10(caps.isoRange.upperBound))
                        .disabled(surface.autoExposure)
                }
            }
            if let caps = surface.cameraCapabilities {
                Section("Optics") {
                    if caps.lenses.count > 1 {
                        Picker("Lens", selection: binding(\.lens)) {
                            ForEach(caps.lenses) { Text($0.title).tag($0) }
                        }
                    }
                    if caps.sensitivity == .gain {
                        // A ZWO camera zooms by cropping the sensor: only 1× and 2× keep the star's scale exact.
                        Picker("Zoom", selection: binding(\.zoom)) {
                            Text("1×").tag(1.0)
                            Text("2×").tag(2.0)
                        }
                        .pickerStyle(.segmented)
                    } else {
                        LabeledContent("Zoom") { Text("\(surface.cameraSettings.zoom, specifier: "%.1f")×").monospacedDigit() }
                        Slider(value: binding(\.zoom), in: caps.zoomRange)
                    }
                    if caps.supportsFocusLock {
                        LabeledContent("Camera focus") { Text("\(surface.cameraSettings.lensPosition, specifier: "%.2f")").monospacedDigit() }
                        Slider(value: binding(\.lensPosition), in: 0...1)
                        Text("Leave near 1.0 (infinity) and focus with the telescope.")
                            .font(.caption)
                            .foregroundStyle(.secondaryText)
                    }
                }
            }
        }
        .formStyle(.grouped)
    }

    private func binding<T>(_ kp: WritableKeyPath<CameraSettings, T>) -> Binding<T> {
        Binding(
            get: { surface.cameraSettings[keyPath: kp] },
            set: { v in
                var s = surface.cameraSettings
                s[keyPath: kp] = v
                surface.setCameraSettings(s)
            }
        )
    }

    private func logBinding(_ kp: WritableKeyPath<CameraSettings, Double>) -> Binding<Double> {
        Binding(
            get: { log10(max(surface.cameraSettings[keyPath: kp], 1e-6)) },
            set: { v in
                var s = surface.cameraSettings
                s[keyPath: kp] = pow(10, v)
                surface.setCameraSettings(s)
            }
        )
    }

    static func formatExposure(_ t: Double) -> String {
        if t >= 0.3 { return String(format: "%.1f s", t) }
        return "1/\(Int((1 / t).rounded())) s"
    }
}
