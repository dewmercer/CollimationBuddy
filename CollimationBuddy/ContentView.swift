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
        case .scopeCamera: "Connect a ZWO camera to this Mac. It analyzes the star and drives the telescope."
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
}

struct ContentView: View {
    @AppStorage("appRole") private var storedRole: String = ""

    private var role: AppRole? { AppRole(rawValue: storedRole) }

    var body: some View {
        NavigationStack {
            Group {
                switch role {
                case .scopeCamera: ScopeCameraView()
                case .remote: RemoteRootView()
                case nil: RoleSelectionView { storedRole = $0.rawValue }
                }
            }
            .environment(\.changeRole, ChangeRoleAction { storedRole = "" })
            .toolbar {
                // Shown until a session starts; the session screen has it in Settings.
                if role != nil {
                    ToolbarItem(placement: Self.changeRolePlacement) {
                        Button("Change Role", systemImage: "arrow.left.arrow.right") { storedRole = "" }
                    }
                }
            }
        }
    }
}

extension ContentView {
    fileprivate static var changeRolePlacement: ToolbarItemPlacement {
        #if os(macOS)
        .navigation
        #else
        .topBarLeading
        #endif
    }
}

struct RoleSelectionView: View {
    var onSelect: (AppRole) -> Void

    var body: some View {
        List {
            Section {
                ForEach(orderedRoles) { role in
                    Button { onSelect(role) } label: {
                        Label {
                            VStack(alignment: .leading, spacing: 4) {
                                Text(role.title).font(.headline)
                                Text(role.summary).font(.subheadline).foregroundStyle(.secondary)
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
        }
        .navigationTitle("Collimation Buddy")
    }

    /// The device's default role is listed first.
    private var orderedRoles: [AppRole] {
        let first = AppRole.deviceDefault
        return [first] + AppRole.allCases.filter { $0 != first }
    }
}

#Preview("Role selection") {
    NavigationStack { RoleSelectionView { _ in } }
}
