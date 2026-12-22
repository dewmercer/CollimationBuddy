// Packages/CollimationKit/Tests/CollimationKitTests/RemoteHostLimitTests.swift
//
// Purpose:
//   What connections that never pair can use up on the scope camera, and listening again
//   after the network listener failed.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CryptoKit
import Foundation
import Network
import Synchronization
import Testing
@testable import RemoteLink

extension RemoteHost {
    /// A host for tests that are not about its time limits: with every test running at once, a
    /// connection can wait longer than those for its turn.
    /// - Parameters:
    ///   - deviceName: The scope camera's name.
    ///   - pairing: Its tokens.
    ///   - uptime: The clock for the pause after wrong PINs.
    /// - Returns: The host.
    static func patient(deviceName: String, pairing: PairingStore = .inMemory(),
                        uptime: @escaping @Sendable () -> TimeInterval = { ProcessInfo.processInfo.systemUptime }) -> RemoteHost {
        let host = RemoteHost(deviceName: deviceName, advertise: false, pairing: pairing, uptime: uptime)
        host.limits.helloTime = 100_000
        host.limits.pairingTime = 100_000
        return host
    }
}

struct RemoteHostLimitTests {
    /// A host with some limits changed; there are no time limits unless `change` sets them.
    /// - Parameter change: Changes the limits.
    /// - Returns: The host.
    static func host(_ change: (inout RemoteHost.Limits) -> Void) -> RemoteHost {
        let host = RemoteHost.patient(deviceName: "Scope")
        change(&host.limits)
        return host
    }

    /// Connects a remote that asks to pair and then says nothing. Returns once it was asked for the PIN.
    /// - Parameters:
    ///   - host: The host.
    ///   - name: The remote's name.
    /// - Returns: The remote.
    /// - Throws: When it isn't asked for a PIN.
    static func askToPair(_ host: RemoteHost, name: String) async throws -> RawPeer {
        let pair = TappedLink.Pair()
        let peer = RawPeer(pair)
        host.attach { pair.make($0) }
        var inbox = peer.messages.makeAsyncIterator()
        _ = await inbox.next() // the host's hello: before that there is nobody to hear ours
        peer.send(try WireCodec.encodeJSON(RemoteCommand.hello(HelloInfo(
            deviceName: name, deviceID: UUID().uuidString,
            keyShare: Curve25519.KeyAgreement.PrivateKey().publicKey.rawRepresentation))))
        _ = await inbox.next()
        return peer
    }

    /// Whether the host hangs up within `seconds`.
    /// - Parameters:
    ///   - peer: The remote.
    ///   - seconds: How long to wait. Valid range: above 0.
    /// - Returns: Whether it did.
    static func isDropped(_ peer: RawPeer, within seconds: Double = 60) async -> Bool {
        await withTaskGroup(of: Bool.self) { group in
            group.addTask { for await _ in peer.messages {}; return !Task.isCancelled }
            group.addTask { try? await Task.sleep(for: .seconds(seconds)); return false }
            defer { group.cancelAll() }
            return await group.next()!
        }
    }

    /// A connection that says nothing is dropped.
    @Test func aSilentConnectionIsDropped() async {
        let host = Self.host { $0.helloTime = 0.05 }
        let pair = TappedLink.Pair()
        let peer = RawPeer(pair)
        host.attach { pair.make($0) }
        #expect(await Self.isDropped(peer))
        host.stop()
    }

    /// A PIN that nobody enters is withdrawn.
    @Test func aPINThatIsNeverEnteredIsWithdrawn() async throws {
        let host = Self.host { $0.pairingTime = 0.05 }
        let peer = try await Self.askToPair(host, name: "iPad")
        #expect(await Self.isDropped(peer))
        host.stop()
    }

    /// Too many connections push out the oldest.
    @Test func aFloodOfConnectionsDropsTheOldest() async {
        let host = Self.host { $0.maxUnadmitted = 2 }
        let peers = (0..<3).map { _ in
            let pair = TappedLink.Pair()
            let peer = RawPeer(pair)
            host.attach { pair.make($0) }
            return peer
        }
        #expect(await Self.isDropped(peers[0]))
        #expect(await !Self.isDropped(peers[2], within: 0.2))
        host.stop()
    }

    /// Only a few remotes can be pairing at a time.
    @Test func onlyAFewRemotesPairAtATime() async throws {
        let host = Self.host { $0.maxPairing = 1 }
        let first = try await Self.askToPair(host, name: "First")
        let second = try await Self.askToPair(host, name: "Second")
        #expect(await Self.isDropped(first))
        #expect(await !Self.isDropped(second, within: 0.2))
        host.stop()
    }

    /// Long device names are cut off.
    @Test func longDeviceNamesAreShortened() {
        #expect(Pairing.displayName("Dave's iPad") == "Dave's iPad")
        #expect(Pairing.displayName(String(repeating: "x", count: 5000)).count == 40)
        #expect(Pairing.displayName("a\nb\u{202E}c") == "a b c")
        #expect(Pairing.displayName(" \n ") == "Unknown device")
    }

    /// The host listens again after its listener failed.
    @Test func listeningStartsAgainAfterAFailure() async {
        let host = Self.host { $0.listenerRetry = 0.05 }
        let tries = Mutex(0)
        host.makeListener = {
            if tries.withLock({ $0 += 1; return $0 }) == 1 { throw NWError.posix(.EADDRINUSE) }
            return try NWListener(using: RemoteLink.parameters(), on: .any)
        }
        host.start()
        let result = await withTaskGroup(of: [String].self) { group in
            group.addTask {
                var seen: [String] = []
                for await e in host.events {
                    if case .failed = e { seen.append("failed") }
                    if case .ready = e { return seen + ["ready"] }
                }
                return seen
            }
            group.addTask { try? await Task.sleep(for: .seconds(60)); return ["timeout"] }
            defer { group.cancelAll() }
            return await group.next()!
        }
        #expect(result == ["failed", "ready"])
        host.stop()
    }
}
