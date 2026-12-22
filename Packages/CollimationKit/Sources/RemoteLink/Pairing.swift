import CryptoKit
import Foundation

/// First-time pairing: the scope camera shows a PIN that the remote must enter. Once paired,
/// the remote keeps a secret token and proves it holds it on every later connection, so the
/// PIN is only needed once per remote.
///
/// Neither the PIN nor the token is sent in the clear after pairing: each proof is an
/// HMAC over a fresh nonce from the scope camera, so a recorded proof cannot be replayed.
public enum Pairing {
    public static let pinLength = 6
    /// Wrong PINs allowed per connection before the scope camera hangs up.
    public static let maxPINAttempts = 3

    public static func newPIN() -> String {
        (0..<pinLength).map { _ in String(Int.random(in: 0...9)) }.joined()
    }

    public static func randomBytes(_ count: Int) -> Data {
        Data((0..<count).map { _ in UInt8.random(in: 0...255) })
    }

    /// HMAC-SHA256 of the nonce, keyed by the secret (a PIN or a pairing token).
    public static func proof(secret: Data, nonce: Data) -> Data {
        Data(HMAC<SHA256>.authenticationCode(for: nonce, using: SymmetricKey(data: secret)))
    }

    /// Constant-time check of a proof.
    public static func verify(_ proof: Data, secret: Data, nonce: Data) -> Bool {
        HMAC<SHA256>.isValidAuthenticationCode(proof, authenticating: nonce, using: SymmetricKey(data: secret))
    }

    /// Accepts digits only, so "123 456" and "123-456" also work.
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

/// This device's pairing identity and the tokens it shares with its peers
/// (paired remotes on the scope camera, paired scope cameras on a remote).
public final class PairingStore: @unchecked Sendable {
    /// Stable random ID that identifies this device to its peers.
    public let localID: String

    private let lock = NSLock()
    private let defaults: UserDefaults?
    private let tokensKey: String
    private var tokens: [String: Data]

    /// Persists in `defaults` under keys starting with `key`.
    public init(key: String, defaults: UserDefaults = .standard) {
        self.defaults = defaults
        tokensKey = key + ".tokens"
        let idKey = key + ".localID"
        if let id = defaults.string(forKey: idKey) {
            localID = id
        } else {
            localID = UUID().uuidString
            defaults.set(localID, forKey: idKey)
        }
        tokens = defaults.dictionary(forKey: tokensKey) as? [String: Data] ?? [:]
    }

    private init(inMemoryWithID id: String) {
        defaults = nil
        tokensKey = ""
        localID = id
        tokens = [:]
    }

    /// For tests: nothing is saved.
    public static func inMemory() -> PairingStore {
        PairingStore(inMemoryWithID: UUID().uuidString)
    }

    /// Scope-camera side: the remotes it has paired with.
    public static let pairedRemotes = PairingStore(key: "remoteLink.pairedRemotes")
    /// Remote side: the scope cameras it has paired with.
    public static let pairedHosts = PairingStore(key: "remoteLink.pairedHosts")

    public func token(for peerID: String) -> Data? {
        lock.withLock { tokens[peerID] }
    }

    public func setToken(_ token: Data?, for peerID: String) {
        lock.withLock {
            tokens[peerID] = token
            defaults?.set(tokens, forKey: tokensKey)
        }
    }

    public var pairedCount: Int {
        lock.withLock { tokens.count }
    }

    public func removeAll() {
        lock.withLock {
            tokens.removeAll()
            defaults?.set(tokens, forKey: tokensKey)
        }
    }
}

/// A remote waiting to pair; the scope camera shows `pin` until it is entered or the remote leaves.
public struct PairingRequest: Identifiable, Sendable, Equatable {
    public let id: String
    public let deviceName: String
    public let pin: String
}
