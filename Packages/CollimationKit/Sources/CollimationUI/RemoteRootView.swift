// Packages/CollimationKit/Sources/CollimationUI/RemoteRootView.swift
//
// Purpose:
//   The remote's start screen: finding scope cameras, connecting, entering the PIN and connecting
//   again after a drop.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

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
    /// Scope cameras found on the network and (when searching) over Bluetooth.
    var hosts: [DiscoveredHost] { networkHosts + bluetoothHosts }
    private(set) var session: RemoteSession?
    private(set) var lastError: String?
    /// After an unexpected drop: the scope camera being reconnected to.
    private(set) var reconnectingTo: DiscoveredHost?
    /// Also look for scope cameras over Bluetooth LE (asks for Bluetooth permission).
    private(set) var searchesBluetooth = UserDefaults.standard.bool(forKey: "searchBluetooth")
    /// Why Bluetooth scope cameras cannot be found, or nil.
    private(set) var bluetoothProblem: String?

    private var networkHosts: [DiscoveredHost] = []
    private var bluetoothHosts: [DiscoveredHost] = []
    @ObservationIgnored private var browser: RemoteBrowser?
    @ObservationIgnored private var browseTask: Task<Void, Never>?
    @ObservationIgnored private var bluetoothBrowser: BluetoothBrowser?
    @ObservationIgnored private var bluetoothTask: Task<Void, Never>?
    @ObservationIgnored private var isBrowsing = false
    /// Reconnect automatically to the last scope camera, unless the user disconnected from it.
    @ObservationIgnored private var autoConnect = true
    @ObservationIgnored private let lastHostKey = "lastRemoteHost"
    @ObservationIgnored private var reconnectTask: Task<Void, Never>?
    /// Seconds between reconnection attempts.
    static let reconnectInterval = 2.0

    /// This device's name, as the scope camera shows it.
    static var deviceName: String {
        #if canImport(UIKit)
        UIDevice.current.name
        #else
        Host.current().localizedName ?? "Mac"
        #endif
    }

    /// Starts looking for scope cameras on the network, and over Bluetooth when that is on.
    func startBrowsing() {
        isBrowsing = true
        if browser == nil {
            let b = RemoteBrowser()
            browser = b
            let stream = b.hosts
            b.start()
            browseTask = Task { [weak self] in
                for await found in stream {
                    self?.networkHosts = found
                    self?.hostsChanged()
                }
            }
        }
        updateBluetoothScan()
    }

    /// Stops looking.
    func stopBrowsing() {
        isBrowsing = false
        browser?.stop()
        browser = nil
        browseTask?.cancel()
        browseTask = nil
        stopBluetooth()
    }

    /// Turns looking over Bluetooth on or off, and remembers it.
    /// - Parameter on: Whether to look.
    func setSearchesBluetooth(_ on: Bool) {
        searchesBluetooth = on
        UserDefaults.standard.set(on, forKey: "searchBluetooth")
        updateBluetoothScan()
    }

    /// Scanning takes radio time from a Bluetooth session, so it pauses while one is open.
    private var bluetoothScanPaused: Bool {
        session?.isBluetooth ?? false
    }

    /// Starts or stops the Bluetooth search to fit the settings and what is shown.
    private func updateBluetoothScan() {
        if searchesBluetooth, isBrowsing, !bluetoothScanPaused { startBluetooth() } else { stopBluetooth(keepHosts: bluetoothScanPaused) }
    }

    /// Starts looking over Bluetooth, unless it already does.
    private func startBluetooth() {
        guard bluetoothBrowser == nil else { return }
        let b = BluetoothBrowser()
        bluetoothBrowser = b
        let stream = b.snapshots
        b.start()
        bluetoothTask = Task { [weak self] in
            for await snap in stream {
                self?.bluetoothHosts = snap.hosts
                self?.bluetoothProblem = snap.problem
                self?.hostsChanged()
            }
        }
    }

    /// Stops looking over Bluetooth.
    /// - Parameter keepHosts: Whether the scope cameras found stay in the list.
    private func stopBluetooth(keepHosts: Bool = false) {
        bluetoothBrowser?.stop()
        bluetoothBrowser = nil
        bluetoothTask?.cancel()
        bluetoothTask = nil
        if !keepHosts {
            bluetoothHosts = []
            bluetoothProblem = nil
        }
    }

    /// Connects to the last used scope camera when it appears, if that is wanted.
    private func hostsChanged() {
        if autoConnect, session == nil,
           let last = UserDefaults.standard.string(forKey: lastHostKey),
           let host = hosts.first(where: { $0.id == last }) {
            connect(host)
        }
    }

    /// Connects to a scope camera, leaving any other.
    /// - Parameter host: The scope camera.
    func connect(_ host: DiscoveredHost) {
        session?.disconnect()
        lastError = nil
        let s = RemoteSession(host: host, deviceName: Self.deviceName)
        s.onDisconnected = { [weak self, weak s] reason in
            guard let self, self.session === s else { return }
            self.session = nil
            self.updateBluetoothScan()
            let blocked = reason == RemoteLink.localNetworkDeniedMessage
            self.lastError = blocked ? reason : reason.map { "Disconnected: \($0)" } ?? "Disconnected from \(host.name)."
            // A version mismatch will not fix itself; anything else (WiFi blip, the iPhone
            // locked for a moment) is worth retrying until the user gives up.
            // A wrong PIN needs the user to try again, which shows a new PIN.
            let fatal = (reason?.contains("different version") ?? false) || reason == RemoteClient.wrongPINReason
                || BluetoothBrowser.isPermanentProblem(reason) || blocked
            if !fatal { self.startReconnecting(to: host) }
        }
        s.onConnected = { [weak self, weak s] in
            guard let self, self.session === s else { return }
            self.reconnectTask?.cancel()
            self.reconnectTask = nil
            self.reconnectingTo = nil
            self.lastError = nil
        }
        session = s
        updateBluetoothScan()
        UserDefaults.standard.set(host.id, forKey: lastHostKey)
        s.connect()
    }

    /// Tries the same scope camera again every few seconds while it is (re)discovered.
    /// - Parameter target: The scope camera.
    private func startReconnecting(to target: DiscoveredHost) {
        reconnectTask?.cancel()
        reconnectingTo = target
        reconnectTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(Self.reconnectInterval))
                guard let self, !Task.isCancelled, self.reconnectingTo?.id == target.id else { return }
                if self.session != nil { return }
                if let host = self.hosts.first(where: { $0.id == target.id }) {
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

    /// Disconnects, and stays disconnected until the user connects again.
    func disconnect() {
        autoConnect = false
        reconnectTask?.cancel()
        reconnectTask = nil
        reconnectingTo = nil
        let s = session
        session = nil
        s?.disconnect()
        updateBluetoothScan()
        lastError = nil
    }
}

/// Root of the remote-control UI shared by iPad, iPhone (remote role) and Mac.
public struct RemoteRootView: View {
    @State private var connector = RemoteConnector()

    /// The remote's start screen.
    public init() {}

    public var body: some View {
        Group {
            if let session = connector.session, case .needsPIN(let attemptsLeft) = session.connection {
                PINEntryView(hostName: session.hostName, attemptsLeft: attemptsLeft,
                             onSubmit: { session.submitPIN($0) }, onCancel: { connector.disconnect() })
            } else if let session = connector.session, session.connection == .connected || connector.reconnectingTo == nil {
                SessionView(surface: session, connectedTo: session.connectionLabel,
                            onDisconnect: { connector.disconnect() })
            } else {
                HostListView(connector: connector)
            }
        }
        .onAppear { connector.startBrowsing() }
        .onDisappear { connector.stopBrowsing() }
        .keepsDisplayAwake()
    }
}

/// Shown the first time a remote connects to a scope camera.
struct PINEntryView: View {
    let hostName: String
    let attemptsLeft: Int
    let onSubmit: (String) -> Void
    let onCancel: () -> Void

    @State private var pin = ""
    @FocusState private var focused: Bool

    private var digits: String { Pairing.normalizedPIN(pin) }

    var body: some View {
        VStack(spacing: 20) {
            Image(systemName: "lock.iphone").font(.system(size: 48)).foregroundStyle(.secondaryText)
            Text("Pair with \(hostName)").font(.title2.bold())
            Text("Enter the \(Pairing.pinLength)-digit PIN shown on the scope camera. You only need to do this once.")
                .multilineTextAlignment(.center)
                .foregroundStyle(.secondaryText)
                .frame(maxWidth: 360)
            TextField("PIN", text: $pin)
                .font(.system(size: 34, weight: .semibold, design: .monospaced))
                .multilineTextAlignment(.center)
                .frame(maxWidth: 240)
                .textFieldStyle(.roundedBorder)
                #if os(iOS)
                .keyboardType(.numberPad)
                .textContentType(.oneTimeCode)
                #endif
                .focused($focused)
                .onSubmit(submit)
                .onChange(of: pin) { _, new in
                    let d = Pairing.normalizedPIN(new)
                    if d.count > Pairing.pinLength { pin = String(d.prefix(Pairing.pinLength)) }
                }
            if attemptsLeft < Pairing.maxPINAttempts {
                Text("Wrong PIN. \(attemptsLeft) attempt\(attemptsLeft == 1 ? "" : "s") left.")
                    .foregroundStyle(.orange)
            }
            HStack(spacing: 16) {
                Button("Cancel", role: .cancel, action: onCancel)
                Button("Pair", action: submit)
                    .prominentButton()
                    .disabled(digits.count != Pairing.pinLength)
            }
        }
        .padding()
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .onAppear { focused = true }
        .onChange(of: attemptsLeft) { _, _ in pin = "" }
    }

    /// Sends the PIN once it has all its digits.
    private func submit() {
        guard digits.count == Pairing.pinLength else { return }
        onSubmit(digits)
    }
}

struct HostListView: View {
    let connector: RemoteConnector

    var body: some View {
        List {
            if let target = connector.reconnectingTo {
                Section {
                    HStack(spacing: 12) {
                        ProgressView()
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Reconnecting to \(target.name)\(target.isBluetooth ? " over Bluetooth" : "")…")
                            if let error = connector.lastError {
                                Text(error).font(.caption).foregroundStyle(.secondaryText)
                            }
                        }
                        Spacer()
                        Button("Stop") { connector.cancelReconnecting() }
                    }
                } footer: {
                    Text("Keep Collimation Buddy open on the scope camera and both devices on the same WiFi or hotspot.")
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
                            Label {
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(host.name)
                                    Text(host.isBluetooth ? "Bluetooth" : "WiFi")
                                        .font(.caption).foregroundStyle(.secondaryText)
                                }
                            } icon: {
                                Image(systemName: host.isBluetooth ? "dot.radiowaves.left.and.right" : "wifi")
                            }
                        }
                    }
                }
            } header: {
                Text("Scope Cameras")
            } footer: {
                Text("On the iPhone or Mac at your telescope, open Collimation Buddy and choose Scope Camera. If it is connected to the SkyPortal WiFi, use Bluetooth (SkyPortal accepts only one device), or, with an iPhone, turn on its Personal Hotspot and join this device to it.")
            }
            Section {
                Toggle(isOn: Binding(get: { connector.searchesBluetooth }, set: { connector.setSearchesBluetooth($0) })) {
                    Label("Search over Bluetooth", systemImage: "dot.radiowaves.left.and.right")
                }
                if let problem = connector.bluetoothProblem {
                    Label(problem, systemImage: "exclamationmark.triangle").foregroundStyle(.orange)
                }
            } footer: {
                Text("Connects without WiFi when the scope camera has Allow Bluetooth Remotes on (Settings › Remote Control). Bluetooth is slower: the image is smaller and updates less often. Stay within about 10 m.")
            }
            Section { AboutButton() }
        }
        .navigationTitle("Connect to Remote")
    }
}
