// Packages/CollimationKit/Sources/RemoteLink/Pairing.swift
//
// Purpose:
//   Pairing a remote with the scope camera: the PIN, the proofs, the pause after wrong guesses, and
//   where the tokens are kept.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CryptoKit
import Foundation
import Security

/// First-time pairing: the scope camera shows a PIN that the remote must enter. Once paired,
/// the remote keeps a secret token and proves it holds it on every later connection, so the
/// PIN is only needed once per remote.
///
/// Neither the PIN nor the token is sent in the clear after pairing: each proof is an
/// HMAC over a fresh nonce from the scope camera, so a recorded proof cannot be replayed.
public enum Pairing {
    /// How many digits a PIN has.
    public static let pinLength = 6
    /// Wrong PINs allowed per connection before the scope camera hangs up.
    public static let maxPINAttempts = 3

    /// Makes a random PIN.
    /// - Returns: `pinLength` digits.
    public static func newPIN() -> String {
        (0..<pinLength).map { _ in String(Int.random(in: 0...9)) }.joined()
    }

    /// Makes random bytes that can't be predicted.
    /// - Parameter count: How many. Valid range: 0 or more.
    /// - Returns: The bytes.
    public static func randomBytes(_ count: Int) -> Data {
        Data((0..<count).map { _ in UInt8.random(in: 0...255) })
    }

    /// HMAC-SHA256 of the nonce, keyed by the secret (a PIN or a pairing token).
    /// - Parameters:
    ///   - secret: The PIN's digits or the pairing token.
    ///   - nonce: The bytes the proof is about.
    /// - Returns: The proof, 32 bytes.
    public static func proof(secret: Data, nonce: Data) -> Data {
        Data(HMAC<SHA256>.authenticationCode(for: nonce, using: SymmetricKey(data: secret)))
    }

    /// Constant-time check of a proof.
    /// - Parameters:
    ///   - proof: The proof received.
    ///   - secret: The PIN's digits or the pairing token.
    ///   - nonce: The bytes the proof is about.
    /// - Returns: Whether it is right.
    public static func verify(_ proof: Data, secret: Data, nonce: Data) -> Bool {
        HMAC<SHA256>.isValidAuthenticationCode(proof, authenticating: nonce, using: SymmetricKey(data: secret))
    }

    /// A name sent by another device, made fit to show: one line, without control or invisible
    /// characters, and at most 40 characters long.
    /// - Parameter name: The name received.
    /// - Returns: The name to show; never empty.
    static func displayName(_ name: String) -> String {
        let bad = CharacterSet.controlCharacters.union(.newlines).union(.illegalCharacters)
        let clean = name.prefix(200).unicodeScalars.split { bad.contains($0) }.map { String($0) }
            .joined(separator: " ").trimmingCharacters(in: .whitespaces)
        return clean.isEmpty ? "Unknown device" : String(clean.prefix(40))
    }

    /// Accepts digits only, so "123 456" and "123-456" also work.
    /// - Parameter text: What the user typed.
    /// - Returns: The digits.
    public static func normalizedPIN(_ text: String) -> String {
        text.filter(\.isWholeNumber)
    }
}

/// Slows down PIN guessing. Wrong PINs are counted over all connections, because a new connection
/// costs an attacker nothing: after every few of them nobody can pair for a while, longer each
/// time. Remotes that are paired already are not affected.
struct PairingLockout: Sendable {
    /// Wrong PINs, over all connections, that start a pause.
    static let guessesPerPause = 3
    /// The first pause, seconds; each further one is twice as long.
    static let firstPause: TimeInterval = 30
    /// The longest pause, seconds: at 3 guesses every 5 minutes a 6-digit PIN holds for years.
    static let longestPause: TimeInterval = 300

    private var wrongGuesses = 0
    private var nextPause = firstPause
    private var pausedUntil = -TimeInterval.infinity

    /// Whether pairing is paused.
    /// - Parameter time: Monotonic time, seconds.
    /// - Returns: True while no PIN is given out.
    func isPaused(at time: TimeInterval) -> Bool { time < pausedUntil }

    /// Counts a wrong PIN.
    /// - Parameter time: Monotonic time, seconds.
    /// - Returns: True when this one starts a pause.
    mutating func wrongGuess(at time: TimeInterval) -> Bool {
        wrongGuesses += 1
        guard wrongGuesses >= Self.guessesPerPause else { return false }
        wrongGuesses = 0
        pausedUntil = time + nextPause
        nextPause = min(2 * nextPause, Self.longestPause)
        return true
    }

    /// A remote paired with the right PIN: starts afresh.
    mutating func paired() { self = PairingLockout() }
}

/// Where a `PairingStore` keeps its tokens. They are secrets: whoever has one can connect.
struct TokenVault: Sendable {
    /// The saved tokens by peer ID, or nil when there are none or they can't be read.
    let load: @Sendable () -> [String: Data]?
    /// Replaces the saved tokens. Returns false when they could not be saved.
    let save: @Sendable ([String: Data]) -> Bool

    /// One Keychain item holding all the tokens. It stays on this device: it is in no backup that
    /// another device could restore, and does not sync.
    ///
    /// The Keychain refuses an app without an application identifier (an unsigned build, or a Mac
    /// build without a provisioning profile); saving then returns false.
    /// - Parameter service: Tells this item from the app's others.
    /// - Returns: The vault; it reads and writes only when used.
    static func keychain(service: String) -> TokenVault {
        let item: @Sendable () -> [CFString: Any] = {
            [kSecClass: kSecClassGenericPassword, kSecAttrService: service, kSecAttrAccount: "tokens",
             kSecUseDataProtectionKeychain: true]
        }
        return TokenVault(load: {
            var query = item()
            query[kSecReturnData] = true
            var found: CFTypeRef?
            guard SecItemCopyMatching(query as CFDictionary, &found) == errSecSuccess, let data = found as? Data else { return nil }
            return try? PropertyListDecoder().decode([String: Data].self, from: data)
        }, save: { tokens in
            if tokens.isEmpty {
                let status = SecItemDelete(item() as CFDictionary)
                return status == errSecSuccess || status == errSecItemNotFound
            }
            guard let data = try? PropertyListEncoder().encode(tokens) else { return false }
            let values: [CFString: Any] = [kSecValueData: data, kSecAttrAccessible: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly]
            let status = SecItemUpdate(item() as CFDictionary, values as CFDictionary)
            guard status == errSecItemNotFound else { return status == errSecSuccess }
            return SecItemAdd(item().merging(values) { $1 } as CFDictionary, nil) == errSecSuccess
        })
    }
}

/// This device's pairing identity and the tokens it shares with its peers
/// (paired remotes on the scope camera, paired scope cameras on a remote).
public final class PairingStore: @unchecked Sendable {
    /// Stable random ID that identifies this device to its peers.
    public let localID: String

    private let lock = NSLock()
    private let defaults: UserDefaults?
    private let vault: TokenVault?
    /// Where earlier versions kept the tokens. Still used while the vault can't be written; what is
    /// here is then newer than the vault.
    private let tokensKey: String
    private var tokens: [String: Data]

    /// Persists the ID in `defaults` under keys starting with `key`, and the tokens in `vault`.
    /// - Parameters:
    ///   - key: The start of the settings' names.
    ///   - defaults: The app's settings.
    ///   - vault: Where the tokens go.
    init(key: String, defaults: UserDefaults, vault: TokenVault) {
        self.defaults = defaults
        self.vault = vault
        tokensKey = key + ".tokens"
        let idKey = key + ".localID"
        if let id = defaults.string(forKey: idKey) {
            localID = id
            if let unmoved = defaults.dictionary(forKey: tokensKey) as? [String: Data] {
                tokens = unmoved
                persist()
            } else {
                tokens = vault.load() ?? [:]
            }
        } else {
            // A new install. The Keychain outlives a deleted app, but its pairings shouldn't.
            localID = UUID().uuidString
            defaults.set(localID, forKey: idKey)
            tokens = [:]
            persist()
        }
    }

    /// Saves the tokens in the vault, or in UserDefaults when that fails.
    private func persist() {
        guard let vault else { return }
        if vault.save(tokens) {
            defaults?.removeObject(forKey: tokensKey)
        } else {
            defaults?.set(tokens, forKey: tokensKey)
        }
    }

    /// A store that is gone with the app.
    /// - Parameter id: This device's ID.
    private init(inMemoryWithID id: String) {
        defaults = nil
        vault = nil
        tokensKey = ""
        localID = id
        tokens = [:]
    }

    /// For tests: nothing is saved.
    /// - Returns: A store with a new ID and no tokens.
    public static func inMemory() -> PairingStore {
        PairingStore(inMemoryWithID: UUID().uuidString)
    }

    /// Scope-camera side: the remotes it has paired with.
    public static let pairedRemotes = PairingStore(key: "remoteLink.pairedRemotes", defaults: .standard,
                                                   vault: .keychain(service: "remoteLink.pairedRemotes"))
    /// Remote side: the scope cameras it has paired with.
    public static let pairedHosts = PairingStore(key: "remoteLink.pairedHosts", defaults: .standard,
                                                 vault: .keychain(service: "remoteLink.pairedHosts"))

    /// The token shared with a device.
    /// - Parameter peerID: The other device's ID.
    /// - Returns: The token, or nil when it isn't paired.
    public func token(for peerID: String) -> Data? {
        lock.withLock { tokens[peerID] }
    }

    /// Saves the token shared with a device.
    /// - Parameters:
    ///   - token: The token, or nil to forget the device.
    ///   - peerID: The other device's ID.
    public func setToken(_ token: Data?, for peerID: String) {
        lock.withLock {
            tokens[peerID] = token
            persist()
        }
    }

    public var pairedCount: Int {
        lock.withLock { tokens.count }
    }

    /// Forgets every paired device.
    public func removeAll() {
        lock.withLock {
            tokens.removeAll()
            persist()
        }
    }
}

/// A remote waiting to pair; the scope camera shows `pin` until it is entered or the remote leaves.
public struct PairingRequest: Identifiable, Sendable, Equatable {
    public let id: String
    public let deviceName: String
    public let pin: String
}
