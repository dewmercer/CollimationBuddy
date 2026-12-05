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
    /// After an unexpected drop: the scope camera being reconnected to.
    private(set) var reconnectingTo: String?

    @ObservationIgnored private var browser: RemoteBrowser?
    @ObservationIgnored private var browseTask: Task<Void, Never>?
    /// Reconnect automatically to the last scope camera, unless the user disconnected from it.
    @ObservationIgnored private var autoConnect = true
    @ObservationIgnored private let lastHostKey = "lastRemoteHost"
    @ObservationIgnored private var reconnectTask: Task<Void, Never>?
    /// Seconds between reconnection attempts.
    static let reconnectInterval = 2.0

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
            // A version mismatch will not fix itself; anything else (WiFi blip, the iPhone
            // locked for a moment) is worth retrying until the user gives up.
            let fatal = reason?.contains("different version") ?? false
            if !fatal { self.startReconnecting(to: host.name) }
        }
        s.onConnected = { [weak self, weak s] in
            guard let self, self.session === s else { return }
            self.reconnectTask?.cancel()
            self.reconnectTask = nil
            self.reconnectingTo = nil
            self.lastError = nil
        }
        session = s
        UserDefaults.standard.set(host.name, forKey: lastHostKey)
        s.connect()
    }

    /// Tries the same scope camera again every few seconds while it is (re)discovered.
    private func startReconnecting(to name: String) {
        reconnectTask?.cancel()
        reconnectingTo = name
        reconnectTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(Self.reconnectInterval))
                guard let self, !Task.isCancelled, self.reconnectingTo == name else { return }
                if self.session != nil { return }
                if let host = self.hosts.first(where: { $0.name == name }) {
                    self.connect(host) // on failure, onDisconnected starts the next round
                    return
                }
            }
        }
    }

    /// Stops trying to reconnect (the user chose to).
    func cancelReconnecting() {
        reconnectTask?.cancel()
        reconnectTask = nil
        reconnectingTo = nil
        autoConnect = false
    }

    func disconnect() {
        autoConnect = false
        reconnectTask?.cancel()
        reconnectTask = nil
        reconnectingTo = nil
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
            if let session = connector.session, session.connection == .connected || connector.reconnectingTo == nil {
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
            if let name = connector.reconnectingTo {
                Section {
                    HStack(spacing: 12) {
                        ProgressView()
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Reconnecting to \(name)…")
                            if let error = connector.lastError {
                                Text(error).font(.caption).foregroundStyle(.secondaryText)
                            }
                        }
                        Spacer()
                        Button("Stop") { connector.cancelReconnecting() }
                    }
                } footer: {
                    Text("Keep Collimation Buddy open on the scope-camera iPhone and both devices on the same WiFi or hotspot.")
                }
            } else if let error = connector.lastError {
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
                Text("On the iPhone at your telescope, open Collimation Buddy and choose Scope Camera. If the iPhone is connected to the SkyPortal WiFi, turn on its Personal Hotspot and join this device to it (SkyPortal accepts only one device).")
            }
        }
        .navigationTitle("Connect")
    }
}
