import CollimationCore
import Foundation
import Observation
import RemoteLink
import SwiftUI
#if canImport(UIKit)
import UIKit
#endif

/// Finds scope cameras and manages the connection to one of them.
@MainActor
@Observable
final class RemoteConnector {
    private(set) var hosts: [DiscoveredHost] = []
    private(set) var session: RemoteSession?
    private(set) var lastError: String?

    @ObservationIgnored private var browser: RemoteBrowser?
    @ObservationIgnored private var browseTask: Task<Void, Never>?
    /// Reconnect automatically to the last scope camera, unless the user disconnected from it.
    @ObservationIgnored private var autoConnect = true
    @ObservationIgnored private let lastHostKey = "lastRemoteHost"

    static var deviceName: String {
        #if canImport(UIKit)
        UIDevice.current.name
        #else
        Host.current().localizedName ?? "Mac"
        #endif
    }

    func startBrowsing() {
        guard browser == nil else { return }
        let b = RemoteBrowser()
        browser = b
        let stream = b.hosts
        b.start()
        browseTask = Task { [weak self] in
            for await found in stream {
                self?.hostsChanged(found)
            }
        }
    }

    func stopBrowsing() {
        browser?.stop()
        browser = nil
        browseTask?.cancel()
        browseTask = nil
    }

    private func hostsChanged(_ found: [DiscoveredHost]) {
        hosts = found
        if autoConnect, session == nil,
           let last = UserDefaults.standard.string(forKey: lastHostKey),
           let host = found.first(where: { $0.name == last }) {
            connect(host)
        }
    }

    func connect(_ host: DiscoveredHost) {
        session?.disconnect()
        lastError = nil
        let s = RemoteSession(host: host, deviceName: Self.deviceName)
        s.onDisconnected = { [weak self, weak s] reason in
            guard let self, self.session === s else { return }
            self.session = nil
            self.lastError = reason.map { "Disconnected: \($0)" } ?? "Disconnected from \(host.name)."
        }
        session = s
        UserDefaults.standard.set(host.name, forKey: lastHostKey)
        s.connect()
    }

    func disconnect() {
        autoConnect = false
        let s = session
        session = nil
        s?.disconnect()
        lastError = nil
    }
}

/// Root of the remote-control UI shared by iPad, iPhone (remote role) and Mac.
public struct RemoteRootView: View {
    @State private var connector = RemoteConnector()

    public init() {}

    public var body: some View {
        Group {
            if let session = connector.session {
                SessionView(surface: session, connectedTo: session.hostName, onDisconnect: { connector.disconnect() })
            } else {
                HostListView(connector: connector)
            }
        }
        .onAppear { connector.startBrowsing() }
        .onDisappear { connector.stopBrowsing() }
    }
}

struct HostListView: View {
    let connector: RemoteConnector

    var body: some View {
        List {
            if let error = connector.lastError {
                Section {
                    Label(error, systemImage: "exclamationmark.triangle")
                        .foregroundStyle(.orange)
                }
            }
            Section {
                if connector.hosts.isEmpty {
                    HStack(spacing: 12) {
                        ProgressView()
                        Text("Looking for scope cameras…").foregroundStyle(.secondaryText)
                    }
                } else {
                    ForEach(connector.hosts) { host in
                        Button {
                            connector.connect(host)
                        } label: {
                            Label(host.name, systemImage: "camera.viewfinder")
                        }
                    }
                }
            } header: {
                Text("Scope Cameras")
            } footer: {
                Text("On the iPhone at your telescope, open CollimationBuddy and choose Scope Camera. If the iPhone is connected to the SkyPortal WiFi, turn on its Personal Hotspot and join this device to it (SkyPortal accepts only one device).")
            }
        }
        .navigationTitle("Connect")
    }
}
