// Packages/CollimationKit/Sources/RemoteLink/LinkSecurity.swift
//
// Purpose:
//   The encryption of the remote link: proving that both sides know the PIN or token, making the
//   keys, and sealing and opening messages.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CryptoKit
import Foundation

/// Encryption for the link between the scope camera and a remote, over WiFi and Bluetooth alike.
///
/// Each connection starts with a fresh X25519 key exchange carried in the two hellos. The
/// remote proves it holds the pairing token (or, the first time, the PIN on the scope camera's
/// screen) with an HMAC over a transcript of that exchange, so a proof cannot be replayed or
/// relayed into another connection. Both sides then derive one key per direction from the
/// exchange *and* the token or PIN: someone who sees every packet still cannot read anything,
/// and a stand-in for either device without the token cannot produce a message the other
/// will accept. The scope camera admits the remote with its first encrypted message, and
/// from then on every message in both directions is sealed with ChaCha20-Poly1305 under a
/// message counter, so messages cannot be altered, replayed, dropped or reordered unnoticed.
///
/// Limit: the PIN has only a million values, so an attacker who sits between the two devices
/// while they pair for the first time could guess it from the remote's proof. Once paired,
/// the 256-bit token protects every later connection.
public enum LinkSecurity {
    /// Length of a public key in bytes.
    static let keyShareSize = 32

    /// What both sides hash: the hellos' identities, the nonce and both key shares.
    /// - Parameters:
    ///   - hostID: The scope camera's ID.
    ///   - remoteID: The remote's ID.
    ///   - nonce: The scope camera's random bytes for this connection.
    ///   - hostKey: The scope camera's public key.
    ///   - remoteKey: The remote's public key.
    /// - Returns: The hash, 32 bytes.
    static func transcript(hostID: String, remoteID: String, nonce: Data, hostKey: Data, remoteKey: Data) -> Data {
        var h = SHA256()
        for part in [Data("CollimationBuddy link v\(RemoteLink.protocolVersion)".utf8), Data(hostID.utf8),
                     Data(remoteID.utf8), nonce, hostKey, remoteKey] {
            var length = UInt32(part.count).bigEndian
            h.update(data: Data(bytes: &length, count: 4)) // unambiguous concatenation
            h.update(data: part)
        }
        return Data(h.finalize())
    }

    /// The remote's proof that it holds `secret` (pairing token, or PIN digits).
    /// - Parameters:
    ///   - secret: The pairing token, or the PIN's digits.
    ///   - transcript: What both sides hashed (see `transcript`).
    /// - Returns: The proof, 32 bytes.
    static func proof(secret: Data, transcript: Data) -> Data {
        Pairing.proof(secret: secret, nonce: transcript)
    }

    /// Checks a proof, taking the same time whether it is right or wrong.
    /// - Parameters:
    ///   - proof: The proof received.
    ///   - secret: The pairing token, or the PIN's digits.
    ///   - transcript: What both sides hashed (see `transcript`).
    /// - Returns: Whether the sender knows the secret.
    static func verify(_ proof: Data, secret: Data, transcript: Data) -> Bool {
        Pairing.verify(proof, secret: secret, nonce: transcript)
    }

    /// Per-direction keys from the key exchange and the shared secret (token or PIN).
    /// - Parameters:
    ///   - privateKey: This side's private key.
    ///   - peerKey: The other side's public key, 32 bytes.
    ///   - secret: The pairing token, or the PIN's digits.
    ///   - transcript: What both sides hashed (see `transcript`).
    ///   - isHost: Whether this side is the scope camera.
    /// - Returns: What seals the messages to send and opens the ones received.
    /// - Throws: A CryptoKit error when `peerKey` isn't a usable key.
    static func keys(
        privateKey: Curve25519.KeyAgreement.PrivateKey, peerKey: Data,
        secret: Data, transcript: Data, isHost: Bool
    ) throws -> (seal: LinkSealer, open: LinkOpener) {
        let peer = try Curve25519.KeyAgreement.PublicKey(rawRepresentation: peerKey)
        let shared = try privateKey.sharedSecretFromKeyAgreement(with: peer)
        var material = shared.withUnsafeBytes { Data($0) }
        material.append(secret)
        let ikm = SymmetricKey(data: material)
        /// The key for one direction, told apart by its label.
        func derive(_ label: String) -> SymmetricKey {
            HKDF<SHA256>.deriveKey(inputKeyMaterial: ikm, salt: transcript, info: Data(label.utf8), outputByteCount: 32)
        }
        let toRemote = derive("scope camera to remote"), toHost = derive("remote to scope camera")
        return isHost
            ? (LinkSealer(key: toRemote), LinkOpener(key: toHost))
            : (LinkSealer(key: toHost), LinkOpener(key: toRemote))
    }

    /// The counter is the nonce: unique per key, and checked in order by the receiver.
    /// - Parameter counter: The message's number.
    /// - Returns: The nonce.
    static func nonce(_ counter: UInt64) -> ChaChaPoly.Nonce {
        var bytes = Data(count: 4)
        var c = counter.bigEndian
        bytes.append(Data(bytes: &c, count: 8))
        return try! ChaChaPoly.Nonce(data: bytes)
    }
}

/// Seals outgoing messages in the order they are sent.
struct LinkSealer {
    private let key: SymmetricKey
    private var counter: UInt64 = 0

    /// Seals messages with a key, counting from 0.
    /// - Parameter key: The key of this direction.
    init(key: SymmetricKey) { self.key = key }

    /// `message` is one encoded wire message; the result is the wire message that carries it.
    /// - Parameter message: The encoded wire message.
    /// - Returns: The sealed message, ready to send.
    mutating func seal(_ message: Data) -> Data {
        let box = try! ChaChaPoly.seal(message, using: key, nonce: LinkSecurity.nonce(counter))
        counter += 1
        return WireCodec.encode(.sealed(box.ciphertext + box.tag))
    }
}

enum LinkSecurityError: Error {
    case cannotOpen
}

/// Opens incoming messages; each must be the next in order.
struct LinkOpener {
    private let key: SymmetricKey
    private var counter: UInt64 = 0

    /// Opens messages sealed with a key, counting from 0.
    /// - Parameter key: The key of this direction.
    init(key: SymmetricKey) { self.key = key }

    /// Returns the wire message that was sealed, or throws (tampered, replayed, reordered or wrong key).
    /// - Parameter sealed: The sealed message's contents.
    /// - Returns: The message.
    /// - Throws: `LinkSecurityError.cannotOpen`, or a CryptoKit error, when it can't be trusted.
    mutating func open(_ sealed: Data) throws -> WireMessage {
        guard sealed.count >= 16 else { throw LinkSecurityError.cannotOpen }
        let box = try ChaChaPoly.SealedBox(nonce: LinkSecurity.nonce(counter),
                                           ciphertext: sealed.dropLast(16), tag: sealed.suffix(16))
        guard let plain = try? ChaChaPoly.open(box, using: key) else { throw LinkSecurityError.cannotOpen }
        var reader = WireReader()
        let messages = try reader.append(plain)
        guard messages.count == 1, let m = messages.first, !m.isSealed else { throw LinkSecurityError.cannotOpen }
        counter += 1
        return m
    }
}
