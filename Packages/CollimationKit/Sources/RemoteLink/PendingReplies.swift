import Foundation

/// Requests a remote waits on: the scope camera sends its answers to every remote, so each one
/// resumes only the requests it made, and gives up after a timeout.
@MainActor
public final class PendingReplies<Key: Hashable, Value: Sendable> {
    private var waiting: [Key: [CheckedContinuation<Value, Never>]] = [:]

    public init() {}

    public func wait(for key: Key, timeout: Duration, default fallback: Value) async -> Value {
        await withCheckedContinuation { continuation in
            waiting[key, default: []].append(continuation)
            Task { [weak self] in
                try? await Task.sleep(for: timeout)
                self?.resolve(key, with: fallback)
            }
        }
    }

    /// Answers everyone waiting for `key`; ignored when nobody is.
    public func resolve(_ key: Key, with value: Value) {
        guard let continuations = waiting.removeValue(forKey: key) else { return }
        for c in continuations { c.resume(returning: value) }
    }
}
