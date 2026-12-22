// Packages/CollimationKit/Sources/RemoteLink/PendingReplies.swift
//
// Purpose:
//   Requests a remote waits on until the scope camera answers or a timeout passes.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// Requests a remote waits on: the scope camera sends its answers to every remote, so each one
/// resumes only the requests it made, and gives up after a timeout. Each request's timeout
/// ends only that request, so a later request for the same key keeps its full time.
@MainActor
public final class PendingReplies<Key: Hashable, Value: Sendable> {
    /// The requests waiting for each key, by request number.
    private var waiting: [Key: [Int: CheckedContinuation<Value, Never>]] = [:]
    /// Numbers the requests; only grows.
    private var nextID = 0

    /// No questions are waiting yet.
    public init() {}

    /// Waits for the answer to a request.
    /// - Parameters:
    ///   - key: What was asked for.
    ///   - timeout: How long to wait, 0 or more.
    ///   - fallback: The value returned if no answer arrives in time.
    /// - Returns: The answer, or `fallback` after `timeout`.
    public func wait(for key: Key, timeout: Duration, default fallback: Value) async -> Value {
        nextID += 1
        let id = nextID
        return await withCheckedContinuation { continuation in
            waiting[key, default: [:]][id] = continuation
            Task { [weak self] in
                try? await Task.sleep(for: timeout)
                self?.expire(key, id, with: fallback)
            }
        }
    }

    /// Answers everyone waiting for `key`; ignored when nobody is.
    /// - Parameters:
    ///   - key: What the answer is for.
    ///   - value: The answer.
    public func resolve(_ key: Key, with value: Value) {
        guard let continuations = waiting.removeValue(forKey: key) else { return }
        for c in continuations.values { c.resume(returning: value) }
    }

    /// Ends one request with the fallback, if it is still waiting.
    /// - Parameters:
    ///   - key: What it asked for.
    ///   - id: The request's number.
    ///   - fallback: The value it returns.
    private func expire(_ key: Key, _ id: Int, with fallback: Value) {
        guard let continuation = waiting[key]?.removeValue(forKey: id) else { return }
        if waiting[key]?.isEmpty == true { waiting[key] = nil }
        continuation.resume(returning: fallback)
    }
}
