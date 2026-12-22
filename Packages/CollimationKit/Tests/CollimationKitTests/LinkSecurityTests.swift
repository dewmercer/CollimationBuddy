// Packages/CollimationKit/Tests/CollimationKitTests/LinkSecurityTests.swift
//
// Purpose:
//   Tests for the encryption of the remote link, with a link in memory whose traffic can be read and
//   changed.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CryptoKit
import Foundation
import Testing
@testable import CollimationCore
@testable import RemoteLink

struct LinkSealingTests {
    /// The keys of both ends.
    /// - Parameters:
    ///   - hostSecret: What the scope camera takes as the secret.
    ///   - remoteSecret: What the remote takes as the secret.
    /// - Returns: The scope camera's and the remote's keys.
    /// - Throws: When the keys can't be made.
    static func keyPair(hostSecret: Data = Data("token".utf8), remoteSecret: Data = Data("token".utf8))
        throws -> (host: (seal: LinkSealer, open: LinkOpener), remote: (seal: LinkSealer, open: LinkOpener)) {
        let hostKey = Curve25519.KeyAgreement.PrivateKey(), remoteKey = Curve25519.KeyAgreement.PrivateKey()
        let transcript = LinkSecurity.transcript(
            hostID: "H", remoteID: "R", nonce: Pairing.randomBytes(32),
            hostKey: hostKey.publicKey.rawRepresentation, remoteKey: remoteKey.publicKey.rawRepresentation)
        let host = try LinkSecurity.keys(privateKey: hostKey, peerKey: remoteKey.publicKey.rawRepresentation,
                                         secret: hostSecret, transcript: transcript, isHost: true)
        let remote = try LinkSecurity.keys(privateKey: remoteKey, peerKey: hostKey.publicKey.rawRepresentation,
                                           secret: remoteSecret, transcript: transcript, isHost: false)
        return (host, remote)
    }

    /// The contents of a sealed message.
    /// - Parameter wire: The bytes sent.
    /// - Returns: The sealed contents.
    /// - Throws: `LinkSecurityError.cannotOpen` when it isn't a sealed message.
    static func sealed(_ wire: Data) throws -> Data {
        var reader = WireReader()
        guard case .sealed(let box)? = try reader.append(wire).first else { throw LinkSecurityError.cannotOpen }
        return box
    }

    /// Messages arrive in both directions.
    @Test func messagesRoundTripInBothDirections() throws {
        var (host, remote) = try Self.keyPair()
        let json = WireCodec.encode(.json(Data(#"{"hello":1}"#.utf8)))
        let frame = WireCodec.encode(.frame(header: Data("h".utf8), image: Data(repeating: 7, count: 5000)))
        for m in [json, frame, json] {
            let box = try Self.sealed(host.seal.seal(m))
            var reader = WireReader()
            #expect(try remote.open.open(box) == reader.append(m).first)
        }
        let back = try Self.sealed(remote.seal.seal(json))
        #expect(try host.open.open(back) == .json(Data(#"{"hello":1}"#.utf8)))
        // A direction's key does not open the other direction's messages.
        var (host2, _) = try Self.keyPair()
        let own = try Self.sealed(host2.seal.seal(json))
        #expect(throws: (any Error).self) { try host2.open.open(own) }
    }

    /// Messages that were changed, repeated or swapped are refused.
    @Test func tamperedReplayedOrReorderedMessagesAreRejected() throws {
        let m = WireCodec.encode(.json(Data("{}".utf8)))
        do {
            var (host, remote) = try Self.keyPair()
            var box = try Self.sealed(host.seal.seal(m))
            box[box.startIndex] ^= 1
            #expect(throws: (any Error).self) { try remote.open.open(box) }
        }
        do {
            var (host, remote) = try Self.keyPair()
            let first = try Self.sealed(host.seal.seal(m))
            _ = try remote.open.open(first)
            #expect(throws: (any Error).self) { try remote.open.open(first) } // replay
        }
        do {
            var (host, remote) = try Self.keyPair()
            _ = try Self.sealed(host.seal.seal(m))
            let second = try Self.sealed(host.seal.seal(m))
            #expect(throws: (any Error).self) { try remote.open.open(second) } // first one dropped
        }
    }

    /// Different secrets give keys that don't fit.
    @Test func aDifferentSecretGivesKeysThatDoNotMatch() throws {
        var (host, remote) = try Self.keyPair(hostSecret: Data("123456".utf8), remoteSecret: Data("123457".utf8))
        let box = try Self.sealed(host.seal.seal(WireCodec.encode(.json(Data("{}".utf8)))))
        #expect(throws: (any Error).self) { try remote.open.open(box) }
    }

    /// A proof counts only for its own key exchange.
    @Test func proofsAreBoundToTheKeyExchange() {
        let a = Pairing.randomBytes(32), b = Pairing.randomBytes(32), n = Pairing.randomBytes(32)
        let t1 = LinkSecurity.transcript(hostID: "H", remoteID: "R", nonce: n, hostKey: a, remoteKey: b)
        let t2 = LinkSecurity.transcript(hostID: "H", remoteID: "R", nonce: n, hostKey: a, remoteKey: Pairing.randomBytes(32))
        let proof = LinkSecurity.proof(secret: Data("123456".utf8), transcript: t1)
        #expect(LinkSecurity.verify(proof, secret: Data("123456".utf8), transcript: t1))
        #expect(!LinkSecurity.verify(proof, secret: Data("123456".utf8), transcript: t2), "relayed into another exchange")
    }
}

/// An in-memory link between two queues that records every byte, like someone listening in.
final class TappedLink: WireTransport, @unchecked Sendable {
    final class Pair: @unchecked Sendable {
        let lock = NSLock()
        var ends: [TappedLink] = []
        /// Every byte sent either way.
        var captured = Data()
        /// Changes bytes in flight (from the end at index 0 or 1, the message number from that end).
        var tamper: ((Int, Int, inout Data) -> Void)?

        /// Makes the next end of the link.
        /// - Parameter queue: The queue the callbacks run on.
        /// - Returns: The end.
        func make(_ queue: DispatchQueue) -> TappedLink {
            lock.withLock {
                let end = TappedLink(pair: self, index: ends.count, queue: queue)
                ends.append(end)
                return end
            }
        }

        /// The end across from one.
        /// - Parameter index: Which end: 0 or 1.
        /// - Returns: The other end, or nil when it doesn't exist yet.
        func other(_ index: Int) -> TappedLink? { lock.withLock { ends.count == 2 ? ends[1 - index] : nil } }
    }

    let isLowBandwidth = false
    let linkKind = LinkKind.network
    var onReady: (() -> Void)?
    var onMessage: ((WireMessage) -> Void)?
    var onClose: ((String?) -> Void)?

    private let pair: Pair
    private let index: Int
    private let queue: DispatchQueue
    // queue only
    private var reader = WireReader()
    private var started = false
    private var inbox: [Data] = []
    private var sent = 0
    private var closed = false

    /// One end of the link.
    /// - Parameters:
    ///   - pair: The link.
    ///   - index: Which end: 0 or 1.
    ///   - queue: The queue the callbacks run on.
    init(pair: Pair, index: Int, queue: DispatchQueue) {
        self.pair = pair
        self.index = index
        self.queue = queue
    }

    /// Reports that the link is ready once both ends exist, and delivers what came earlier.
    func start() {
        queue.async { [self] in
            started = true
            let waiting = inbox
            inbox = []
            waiting.forEach(deliver)
            // Ready once both ends exist (the host speaks first).
            /// Waits for the other end.
            @Sendable func whenPaired() {
                if pair.other(index) != nil { onReady?() } else { queue.asyncAfter(deadline: .now() + 0.005, execute: whenPaired) }
            }
            whenPaired()
        }
    }

    /// Sends bytes to the other end, noting them and changing them if the test wants that.
    /// - Parameters:
    ///   - data: The bytes.
    ///   - completion: Called once they are handed over.
    func send(_ data: Data, completion: (@Sendable () -> Void)?) {
        guard !closed else { return }
        var bytes = data
        pair.lock.withLock {
            pair.tamper?(index, sent, &bytes)
            pair.captured.append(bytes)
        }
        sent += 1
        if let other = pair.other(index) {
            let b = bytes
            other.queue.async { other.arrive(b) }
        }
        queue.async { completion?() }
    }

    /// Takes bytes in, keeping them until the end has started.
    /// - Parameter data: The bytes.
    private func arrive(_ data: Data) {
        if started { deliver(data) } else { inbox.append(data) }
    }

    /// Reads the messages in the bytes and passes them on.
    /// - Parameter data: The bytes.
    private func deliver(_ data: Data) {
        guard !closed else { return }
        do {
            for m in try reader.append(data) where !closed { onMessage?(m) }
        } catch {
            close("Received malformed data")
        }
    }

    /// Closes both ends.
    /// - Parameter reason: Why, or nil.
    func close(_ reason: String?) {
        guard !closed else { return }
        closed = true
        if let other = pair.other(index) { other.queue.async { other.close("closed by peer") } }
        let cb = onClose
        onReady = nil
        onMessage = nil
        onClose = nil
        cb?(reason)
    }
}

struct EncryptedLinkTests {
    /// Pairs a remote over a tapped link; returns both ends once connected.
    /// - Parameters:
    ///   - pair: The link.
    ///   - hostStore: The scope camera's tokens.
    ///   - remoteStore: The remote's tokens.
    /// - Returns: Both ends and the remote's events, or nil when they didn't connect.
    static func connect(_ pair: TappedLink.Pair, hostStore: PairingStore = .inMemory(), remoteStore: PairingStore = .inMemory())
        async -> (RemoteHost, RemoteClient, AsyncStream<RemoteClient.Event>.Iterator)? {
        let host = RemoteHost.patient(deviceName: "Scope", pairing: hostStore)
        var hostEvents = host.events.makeAsyncIterator()
        let client = RemoteClient(deviceName: "iPad", pairing: remoteStore) { pair.make($0) }
        var events = client.events.makeAsyncIterator()
        client.start()
        host.attach { pair.make($0) }
        if remoteStore.pairedCount == 0 {
            guard case .pairingRequested(let request)? = await hostEvents.next(),
                  case .pinRequired? = await events.next() else { return nil }
            client.submitPIN(request.pin)
        }
        guard case .connected? = await events.next() else { return nil }
        return (host, client, events)
    }

    /// After pairing, nothing on the link can be read.
    @Test func nothingReadableCrossesTheLinkAfterPairing() async throws {
        let pair = TappedLink.Pair()
        let hostStore = PairingStore.inMemory(), remoteStore = PairingStore.inMemory()
        guard var (host, client, events) = await Self.connect(pair, hostStore: hostStore, remoteStore: remoteStore) else {
            Issue.record("pairing failed")
            return
        }
        var state = MessageCodingTests.state
        state.statusMessage = "SECRET-STATUS-MARKER"
        host.publish(state: state)
        guard case .state(let received)? = await events.next() else {
            Issue.record("no state")
            return
        }
        #expect(received.statusMessage == "SECRET-STATUS-MARKER")
        client.send(.setSoundCues(false))
        let token = try #require(remoteStore.token(for: hostStore.localID))
        try await Task.sleep(for: .milliseconds(50))
        let seen = pair.lock.withLock { pair.captured }
        #expect(seen.range(of: Data(#""deviceName":"iPad""#.utf8)) != nil, "the tap should see the (unencrypted) hellos")
        #expect(seen.range(of: Data("SECRET-STATUS-MARKER".utf8)) == nil, "state travelled in the clear")
        #expect(seen.range(of: Data("setSoundCues".utf8)) == nil, "a command travelled in the clear")
        #expect(seen.range(of: token) == nil, "the pairing token travelled in the clear")
        #expect(seen.range(of: Data(token.base64EncodedString().utf8)) == nil, "the pairing token travelled in the clear")
        client.cancel()
        host.stop()

        // Reconnecting with the saved token: encrypted as well, no PIN.
        let second = TappedLink.Pair()
        guard let again = await Self.connect(second, hostStore: hostStore, remoteStore: remoteStore) else {
            Issue.record("the paired remote should reconnect without a PIN")
            return
        }
        (host, client, events) = again
        host.publish(state: state)
        guard case .state? = await events.next() else {
            Issue.record("no state after reconnecting")
            return
        }
        try await Task.sleep(for: .milliseconds(50))
        #expect(second.lock.withLock { second.captured }.range(of: Data("SECRET-STATUS-MARKER".utf8)) == nil)
        client.cancel()
        host.stop()
    }

    /// A changed message ends the connection.
    @Test func aTamperedMessageEndsTheConnection() async throws {
        let pair = TappedLink.Pair()
        guard let (host, client, events0) = await Self.connect(pair) else {
            Issue.record("pairing failed")
            return
        }
        var events = events0
        // Flip a bit in the next thing the host sends.
        pair.lock.withLock {
            pair.tamper = { index, _, bytes in
                if index == 1, bytes.count > 10 { bytes[bytes.startIndex + bytes.count - 1] ^= 1 }
            }
        }
        host.publish(state: MessageCodingTests.state)
        var ended = false
        while let e = await events.next() {
            if case .state = e { Issue.record("a tampered state was accepted") }
            if case .disconnected = e { ended = true; break }
        }
        #expect(ended)
        client.cancel()
        host.stop()
    }

    /// A remote with a wrong token isn't let in.
    @Test func aWrongTokenIsNotAdmitted() async throws {
        let realHost = PairingStore.inMemory(), remoteStore = PairingStore.inMemory()
        guard let (host, client, _) = await Self.connect(TappedLink.Pair(), hostStore: realHost, remoteStore: remoteStore) else {
            Issue.record("pairing failed")
            return
        }
        client.cancel()
        host.stop()
        let token = try #require(remoteStore.token(for: realHost.localID))
        // A token that does not match: the proof fails, so the scope camera asks for a PIN.
        remoteStore.setToken(Data(token.reversed()), for: realHost.localID)
        let pair = TappedLink.Pair()
        let host2 = RemoteHost.patient(deviceName: "Scope", pairing: realHost)
        let client2 = RemoteClient(deviceName: "iPad", pairing: remoteStore) { pair.make($0) }
        var events = client2.events.makeAsyncIterator()
        client2.start()
        host2.attach { pair.make($0) }
        guard case .pinRequired? = await events.next() else {
            Issue.record("a wrong token must not be admitted")
            return
        }
        client2.cancel()
        host2.stop()
    }
}
