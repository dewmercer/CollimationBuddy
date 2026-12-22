// Packages/CollimationKit/Tests/CollimationKitTests/LinkAttackTests.swift
//
// Purpose:
//   Attacks on the remote link from a peer that does not follow the protocol: a remote that
//   floods PIN guesses, a fake scope camera that sends state, frames and "PIN required"
//   before proving itself, and a stream of tiny messages meant to stall the reader.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CryptoKit
import Foundation
import Synchronization
import Testing
@testable import CollimationCore
@testable import RemoteLink

/// One end of a tapped link driven by the test instead of a `RemoteHost` or `RemoteClient`.
final class RawPeer: @unchecked Sendable {
    let end: TappedLink
    /// Every message that arrives; finishes when the link closes.
    let messages: AsyncStream<WireMessage>

    /// Creates the end and starts it.
    /// - Parameters:
    ///   - pair: The link to join.
    ///   - onReady: Called on the end's queue once both ends exist.
    init(_ pair: TappedLink.Pair, onReady: (@Sendable (RawPeer) -> Void)? = nil) {
        end = pair.make(DispatchQueue(label: "raw-peer"))
        let (stream, continuation) = AsyncStream.makeStream(of: WireMessage.self)
        messages = stream
        end.onMessage = { continuation.yield($0) }
        end.onClose = { _ in continuation.finish() }
        end.onReady = { [unowned self] in onReady?(self) }
        end.start()
    }

    /// Sends one message or several back to back.
    /// - Parameter data: Encoded wire bytes; several messages concatenated arrive in one read.
    func send(_ data: Data) { end.send(data, completion: nil) }
}

struct LinkAttackTests {
    /// Decodes a plaintext JSON message from the scope camera.
    /// - Parameter m: A wire message.
    /// - Returns: The host message, or nil if `m` is not plaintext JSON.
    static func hostMessage(_ m: WireMessage?) -> HostMessage? {
        guard case .json(let data)? = m else { return nil }
        return try? JSONDecoder().decode(HostMessage.self, from: data)
    }

    /// PIN guesses after the last allowed one are not checked, even when they arrive together.
    @Test func pinGuessesBeyondTheLimitAreNotCheckedEvenInOneRead() async throws {
        let pair = TappedLink.Pair()
        let attacker = RawPeer(pair)
        let host = RemoteHost.patient(deviceName: "Scope", pairing: .inMemory())
        var hostEvents = host.events.makeAsyncIterator()
        host.attach { pair.make($0) }
        var inbox = attacker.messages.makeAsyncIterator()

        guard case .hello(let hello)? = Self.hostMessage(await inbox.next()),
              let hostID = hello.deviceID, let nonce = hello.nonce, let hostKey = hello.keyShare else {
            Issue.record("no hello from the scope camera")
            return
        }
        let myKey = Curve25519.KeyAgreement.PrivateKey().publicKey.rawRepresentation
        attacker.send(try WireCodec.encodeJSON(RemoteCommand.hello(
            HelloInfo(deviceName: "Mallory", deviceID: "mallory", keyShare: myKey))))
        // The test cheats and reads the PIN the scope camera shows, so the last guess is right.
        guard case .pairingRequested(let request)? = await hostEvents.next(),
              case .pinRequired(let attempts)? = Self.hostMessage(await inbox.next()) else {
            Issue.record("the scope camera did not ask for a PIN")
            return
        }
        #expect(attempts == 3)
        let transcript = LinkSecurity.transcript(hostID: hostID, remoteID: "mallory", nonce: nonce,
                                                 hostKey: hostKey, remoteKey: myKey)
        var burst = Data()
        let wrong = (0..<10).map { String(format: "%06d", $0) }.filter { $0 != request.pin }.prefix(3)
        for guess in wrong + [request.pin] {
            let proof = LinkSecurity.proof(secret: Data(guess.utf8), transcript: transcript)
            burst.append(try WireCodec.encodeJSON(RemoteCommand.pairingPIN(proof: proof)))
        }
        attacker.send(burst) // all four guesses arrive in a single read

        while let m = await inbox.next() {
            if case .sealed = m { Issue.record("a guess after the third wrong one was accepted") }
        }
        host.stop()
    }

    /// Connects as an unpaired remote that guesses.
    /// - Parameters:
    ///   - host: The scope camera.
    ///   - guesses: How many wrong PINs to send, one after the other.
    /// - Returns: How many times the scope camera asked for a PIN (the first time included).
    /// - Throws: When the connection doesn't get as far as asking for a PIN.
    static func guess(_ host: RemoteHost, wrongPINs guesses: Int) async throws -> Int {
        let pair = TappedLink.Pair()
        let attacker = RawPeer(pair)
        host.attach { pair.make($0) }
        var inbox = attacker.messages.makeAsyncIterator()
        guard case .hello(let hello)? = hostMessage(await inbox.next()),
              let hostID = hello.deviceID, let nonce = hello.nonce, let hostKey = hello.keyShare else { return 0 }
        let myID = UUID().uuidString // a new identity each time, as an attacker would use
        let myKey = Curve25519.KeyAgreement.PrivateKey().publicKey.rawRepresentation
        attacker.send(try WireCodec.encodeJSON(RemoteCommand.hello(
            HelloInfo(deviceName: "Mallory", deviceID: myID, keyShare: myKey))))
        let transcript = LinkSecurity.transcript(hostID: hostID, remoteID: myID, nonce: nonce,
                                                 hostKey: hostKey, remoteKey: myKey)
        var asked = 0
        while case .pinRequired(let left)? = hostMessage(await inbox.next()) {
            asked += 1
            if left == 0 || asked > guesses { break }
            // Not a PIN the scope camera can show, so never right by chance.
            let proof = LinkSecurity.proof(secret: Data("wrong".utf8), transcript: transcript)
            attacker.send(try WireCodec.encodeJSON(RemoteCommand.pairingPIN(proof: proof)))
        }
        attacker.end.close(nil)
        return asked
    }

    /// Wrong PINs on one connection stop pairing on the next.
    @Test func wrongPINsOnOneConnectionStopPairingOnTheNext() async throws {
        let host = RemoteHost.patient(deviceName: "Scope", pairing: .inMemory())
        #expect(try await Self.guess(host, wrongPINs: 3) == 4)
        #expect(try await Self.guess(host, wrongPINs: 3) == 0, "A new connection must not bring new guesses")
        host.stop()
    }

    /// Wrong PINs are counted over all connections.
    @Test func wrongPINsSpreadOverConnectionsAreCountedTogether() async throws {
        let host = RemoteHost.patient(deviceName: "Scope", pairing: .inMemory())
        for _ in 0..<3 { _ = try await Self.guess(host, wrongPINs: 1) }
        #expect(try await Self.guess(host, wrongPINs: 1) == 0)
        host.stop()
    }

    /// Pairing works again after the pause, and the next pause is twice as long.
    @Test func pairingResumesAfterThePauseWhichDoubles() {
        var l = PairingLockout()
        /// Three wrong guesses at a time.
        func threeWrong(at t: TimeInterval) -> [Bool] { (0..<3).map { _ in l.wrongGuess(at: t) } }
        #expect(threeWrong(at: 100) == [false, false, true])
        #expect(l.isPaused(at: 129) && !l.isPaused(at: 130))
        _ = threeWrong(at: 200)
        #expect(l.isPaused(at: 259) && !l.isPaused(at: 260))
        for k in 1...10 { _ = threeWrong(at: Double(k) * 1000) }
        #expect(l.isPaused(at: 10_299) && !l.isPaused(at: 10_300), "never longer than five minutes")
        l.paired()
        _ = threeWrong(at: 20_000)
        #expect(!l.isPaused(at: 20_030), "a paired remote starts it afresh")
    }

    /// A PIN is offered again once the pause is over.
    @Test func aPINIsOfferedAgainOnceThePauseIsOver() async throws {
        let time = Mutex(0.0)
        let host = RemoteHost.patient(deviceName: "Scope", pairing: .inMemory(), uptime: { time.withLock { $0 } })
        _ = try await Self.guess(host, wrongPINs: 3)
        #expect(try await Self.guess(host, wrongPINs: 0) == 0)
        time.withLock { $0 = 31 }
        #expect(try await Self.guess(host, wrongPINs: 0) == 1)
        host.stop()
    }

    /// A fake scope camera that sends its hello, then `extra` before proving itself.
    /// - Parameters:
    ///   - remoteStore: The remote's pairing store.
    ///   - hostID: The scope camera ID the fake claims.
    ///   - extra: Encoded messages sent straight after the hello.
    /// - Returns: The remote's events and the remote, to cancel.
    static func fakeHost(remoteStore: PairingStore, hostID: String, extra: [Data])
        -> (AsyncStream<RemoteClient.Event>.Iterator, RemoteClient, RawPeer) {
        let pair = TappedLink.Pair()
        let client = RemoteClient(deviceName: "iPad", pairing: remoteStore) { pair.make($0) }
        let events = client.events.makeAsyncIterator()
        client.start()
        let fake = RawPeer(pair) { peer in
            let hello = HelloInfo(deviceName: "Scope", deviceID: hostID, nonce: Pairing.randomBytes(32),
                                  keyShare: Curve25519.KeyAgreement.PrivateKey().publicKey.rawRepresentation)
            peer.send(try! WireCodec.encodeJSON(HostMessage.hello(hello)))
            extra.forEach(peer.send)
        }
        return (events, client, fake)
    }

    /// A remote ignores state and frames until the scope camera has proven itself.
    @Test func aRemoteIgnoresStateAndFramesFromAnUnprovenScopeCamera() async throws {
        let jpeg = try #require(ImageCodec.encodeJPEG(LumaImage(width: 8, height: 8,
                                                                pixels: [UInt8](repeating: 9, count: 64))))
        let header = try JSONEncoder().encode(FrameHeader(frameID: 1, width: 8, height: 8, result: nil))
        let (events0, client, fake) = Self.fakeHost(remoteStore: .inMemory(), hostID: "scope", extra: [
            try WireCodec.encodeJSON(HostMessage.state(MessageCodingTests.state)),
            WireCodec.encode(.frame(header: header, image: jpeg)),
            try WireCodec.encodeJSON(HostMessage.pinRequired(attemptsLeft: 3)), // marks the end
        ])
        var events = events0
        // Messages are handled in order, so anything accepted would come before the marker.
        let first = await events.next()
        guard case .pinRequired? = first else {
            Issue.record("expected only the PIN request, got \(String(describing: first))")
            return
        }
        client.cancel()
        _ = fake
    }

    /// A PIN request that isn't proven doesn't cost the saved token.
    @Test func anUnprovenPINRequestKeepsTheSavedToken() async throws {
        let remoteStore = PairingStore.inMemory()
        let token = Pairing.randomBytes(32)
        remoteStore.setToken(token, for: "real-scope")
        // Someone in the middle replays the real scope camera's ID and claims the token failed.
        let (events0, client, fake) = Self.fakeHost(remoteStore: remoteStore, hostID: "real-scope", extra: [
            try WireCodec.encodeJSON(HostMessage.pinRequired(attemptsLeft: 3)),
        ])
        var events = events0
        guard case .pinRequired? = await events.next() else {
            Issue.record("no PIN request")
            return
        }
        #expect(remoteStore.token(for: "real-scope") == token)
        client.cancel()
        _ = fake
    }

    /// Many small messages in one read are taken apart quickly.
    @Test func manyTinyMessagesInOneReadParseInLinearTime() throws {
        // A million five-byte messages (5 MB): copying the rest of the buffer after each one
        // took about 33 s; reading by offset takes well under a second.
        let count = 1_000_000
        var chunk = Data(capacity: count * 5)
        for _ in 0..<count { chunk.append(contentsOf: [0, 0, 0, 1, 0] as [UInt8]) }
        var reader = WireReader()
        let start = ContinuousClock.now
        let messages = try reader.append(chunk)
        #expect(messages.count == count)
        #expect(ContinuousClock.now - start < .seconds(5))
    }

    /// A message cut in two arrives whole.
    @Test func aMessageSplitAcrossReadsStillArrivesWhole() throws {
        let one = WireCodec.encode(.json(Data("first".utf8)))
        let two = WireCodec.encode(.json(Data("second".utf8)))
        let bytes = one + two
        var reader = WireReader()
        // Split inside the second message's length, then inside its payload.
        #expect(try reader.append(bytes.prefix(one.count + 2)) == [.json(Data("first".utf8))])
        #expect(try reader.append(bytes.dropFirst(one.count + 2).prefix(5)) == [])
        #expect(try reader.append(bytes.dropFirst(one.count + 7)) == [.json(Data("second".utf8))])
    }
}
