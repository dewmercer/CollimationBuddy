import SwiftUI

/// Root of the remote-control UI shared by iPad, iPhone (remote role) and Mac.
/// Host discovery and the live view arrive in milestone M4.
public struct RemoteRootView: View {
    public init() {}

    public var body: some View {
        ContentUnavailableView(
            "No scope camera connected",
            systemImage: "dot.radiowaves.left.and.right",
            description: Text("Remote control is not implemented yet.")
        )
    }
}
