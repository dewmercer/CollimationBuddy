// Packages/CollimationKit/Sources/CollimationCore/FinishingWork.swift
//
// Purpose:
//   Keeps track of work that has to finish before the app quits, such as stopping the mount.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// Work that must not be cut off when the app quits.
@MainActor
public final class FinishingWork {
    /// The app's.
    public static let shared = FinishingWork()

    /// The work under way.
    private var tasks: [UUID: Task<Void, Never>] = [:]
    /// What to call when the app quits, by who asked for it.
    private var handlers: [ObjectIdentifier: @MainActor () -> Void] = [:]

    /// Starts with nothing to finish.
    public init() {}

    /// Whether the app may quit at once.
    public var isFinished: Bool { tasks.isEmpty && handlers.isEmpty }

    /// Starts work that quitting waits for.
    /// - Parameter work: The work.
    public func run(_ work: @escaping @MainActor () async -> Void) {
        let id = UUID()
        tasks[id] = Task {
            await work()
            tasks[id] = nil
        }
    }

    /// Sets what to do when the app quits.
    /// - Parameters:
    ///   - owner: Who asks; it must take its handler back before it goes away.
    ///   - handler: Called once when the app quits; it may start more work with `run`. Nil takes the
    ///     earlier handler back.
    public func whenQuitting(_ owner: AnyObject, do handler: (@MainActor () -> Void)?) {
        handlers[ObjectIdentifier(owner)] = handler
    }

    /// Calls the handlers, then waits until all work is done.
    /// - Parameter limit: The longest to wait; work that isn't done by then is left. Zero or more.
    public func finish(within limit: Duration) async {
        let quitting = handlers.values
        handlers = [:]
        for handler in quitting { handler() }
        // Not a task group, which would wait for work that hangs.
        let timer = Task { _ = try? await Task.sleep(for: limit) }
        let waiter = Task {
            while !Task.isCancelled, let task = tasks.values.first { await task.value }
            timer.cancel()
        }
        await timer.value
        waiter.cancel()
    }
}
